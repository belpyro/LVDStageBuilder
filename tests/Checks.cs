using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Diagnostics;
using LVDStageBuilder;
using StageResourceData = LVDStageBuilder.ResourceData;

internal static class Checks
{
    private static int checks;
    private static void Check(bool valid, string message)
    {
        checks++;
        if (!valid) throw new Exception(message);
    }
    private static double Number(ConfigNode node, string key, double fallback = 0)
    {
        double value;
        return double.TryParse(node.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
    }
    private static bool Flag(ConfigNode node, string key) => string.Equals(node.GetValue(key), "True", StringComparison.OrdinalIgnoreCase);
    private static string Hash(string path)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
    }
    private static void Near(double actual, double expected, double tolerance, string message)
    { Check(Math.Abs(actual - expected) <= tolerance, message + ": " + actual.ToString("R", CultureInfo.InvariantCulture)); }

    private static void Main(string[] args)
    {
        if (args[0] == "--ci-unit-only")
        {
            BasicModel(false);
            Bindings(args[1]);
            EngineAndExportChecks(false);
            WindowGeometryChecks();
            Console.WriteLine("Passed " + checks + " cloud model, API metadata, export and window geometry checks. Native KSP persistence and live editor checks were not run.");
            return;
        }
        if (args[0] == "--unit-only")
        {
            BasicModel();
            Bindings(args[1]);
            EngineAndExportChecks();
            StorageAndViewChecks();
            WindowGeometryChecks();
            Console.WriteLine("Passed " + checks + " local model, persistence, API binding and export checks. R7 file checks were not run.");
            return;
        }
        var source = args[0]; var cachePath = args[1]; var output = args[2]; var plugin = args[3];
        Directory.CreateDirectory(output);
        var before = Hash(source);
        BasicModel();
        Bindings(plugin);
        EngineAndExportChecks();
        StorageAndViewChecks();
        WindowGeometryChecks();
        var craft = ConfigNode.Load(source);
        var craftName = craft.GetValue("ship");
        var isR5 = craftName == "R-5";
        Check(isR5 || craftName == "R7-Base Luna-1", "The craft must have an explicit regression fixture.");
        var cache = ConfigNode.Load(cachePath);
        var configs = cache.GetNodes("UrlConfig");
        var partDefinitions = configs.SelectMany(n => n.GetNodes("PART"))
            .GroupBy(n => n.GetValue("name")).ToDictionary(g => g.Key, g => g.First());
        var resourceDefinitions = configs.SelectMany(n => n.GetNodes("RESOURCE_DEFINITION"))
            .GroupBy(n => n.GetValue("name")).ToDictionary(g => g.Key, g => g.First());
        var rfSettings = configs.SelectMany(n => n.GetNodes("RFSETTINGS")).First();
        var massMultiplier = Flag(rfSettings, "useRealisticMass") ? 1 : Number(rfSettings, "engineMassMultiplier", 1);
        var nodes = craft.GetNodes("PART");
        Check(nodes.Length == (isR5 ? 53 : 49), "The craft has the expected fixture part count.");
        var parts = new List<PartData>();
        foreach (var node in nodes)
        {
            var key = node.GetValue("part");
            var name = key.Substring(0, key.LastIndexOf('_'));
            ConfigNode definition;
            if (!partDefinitions.TryGetValue(name, out definition))
                definition = partDefinitions.Values.Single(d => d.GetValue("name").Replace('_', '.') == name.Replace('_', '.'));
            var prefabMass = Number(definition, "mass");
            foreach (var massConfig in definition.GetNodes("MODULE").Where(n => n.GetValue("name") == "ModuleEngineConfigs"))
            {
                var originalMass = Number(massConfig, "origMass", -1);
                if (originalMass <= 0) continue;
                // Saved modMass already includes the selected configuration delta.
                // Reconstruct the DEFAULT prefab configuration, not the selected one.
                var defaultConfig = massConfig.GetNodes("CONFIG").Single(n => n.GetValue("name") == massConfig.GetValue("configuration"));
                prefabMass = originalMass * massMultiplier * Number(defaultConfig, "massMult", 1) * Number(massConfig, "scale", 1);
                var level = (int)Number(massConfig, "techLevel", -1);
                if (level >= 0)
                {
                    var originalLevel = (int)Number(massConfig, "origTechLevel", level);
                    var engineType = massConfig.GetValue("engineType");
                    var levels = rfSettings.GetNode("RF_TECHLEVELS").GetNodes("ENGINETYPE").Single(n => n.GetValue("name") == engineType);
                    if (engineType.Contains("S"))
                        prefabMass *= Number(levels, "TLTWR" + originalLevel) / Number(levels, "TLTWR" + level);
                    else
                    {
                        Func<int, double> isp = tl => double.Parse(levels.GetNode("TLISP" + tl).GetValues("key")
                            .First(s => s.TrimStart().StartsWith("0 ", StringComparison.Ordinal))
                            .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture);
                        prefabMass *= isp(originalLevel) / isp(level);
                    }
                }
            }
            var data = new PartData { Key = key, Title = name, InternalName = name,
                DryKg = Math.Max(Number(definition, "minimumMass"), prefabMass + Number(node, "modMass")) * 1000 };
            data.Symmetry.AddRange(node.GetValues("sym"));
            foreach (var resource in node.GetNodes("RESOURCE"))
            {
                var resourceName = resource.GetValue("name");
                Check(resourceDefinitions.ContainsKey(resourceName), "A craft resource must have an installed density.");
                data.Resources.Add(new StageResourceData { Name = resourceName,
                    Amount = Number(resource, "amount"), Capacity = Number(resource, "maxAmount"),
                    DensityTonnes = Number(resourceDefinitions[resourceName], "density"),
                    FlowEnabled = !resource.HasValue("flowState") || Flag(resource, "flowState") });
            }
            foreach (var engineConfig in node.GetNodes("MODULE").Where(n => n.GetValue("name") == "ModuleEngineConfigs"))
            {
                if (!definition.GetNodes("MODULE").Any(n => (n.GetValue("name") ?? "").StartsWith("ModuleEngines", StringComparison.Ordinal)))
                    continue;
                var active = engineConfig.GetValue("configuration");
                var module = definition.GetNodes("MODULE").Single(n => n.GetValue("name") == "ModuleEngineConfigs");
                var config = module.GetNodes("CONFIG").Single(n => n.GetValue("name") == active);
                var limiterNode = node.GetNodes("MODULE").FirstOrDefault(n => n.GetValue("name") == "ModuleEnginesRF");
                var limiter = limiterNode == null ? 1 : Number(limiterNode, "thrustPercentage", 100) / 100;
                var engine = new EngineData { PartKey = key, Configuration = active, EngineId = "Engine" };
                foreach (var propellant in config.GetNodes("PROPELLANT"))
                    engine.Propellants.Add(new PropellantData { Name = propellant.GetValue("name"),
                        Ratio = Number(propellant, "ratio"), IgnoreForIsp = Flag(propellant, "ignoreForIsp"),
                        DensityTonnes = Number(resourceDefinitions[propellant.GetValue("name")], "density") });
                var curveNode = config.GetNode("atmosphereCurve");
                if (curveNode == null) throw new InvalidOperationException("Missing curve in " + active + ": " + config);
                var curve = curveNode.GetValues("key")
                    .Select(s => s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                    .Select(s => new[] { double.Parse(s[0], CultureInfo.InvariantCulture), double.Parse(s[1], CultureInfo.InvariantCulture) }).ToArray();
                var vac = curve.Single(p => p[0] == 0)[1];
                var baseFlow = Number(config, "maxThrust") * limiter * 1000 / (9.80665 * vac);
                foreach (var point in curve) engine.AddPoint(point[0] * 101.325, point[1], baseFlow);
                data.Engines.Add(engine);
            }
            parts.Add(data);
        }
        var catalog = new StageCatalog();
        if (isR5) ConfigureR5(catalog, parts);
        else
        {
        foreach (var name in new[] { "Boosters", "Core", "Upper", "Probe", "Fairing", "LaunchEquipment" }) catalog.Create(name);
        var tank = parts.First(p => p.InternalName == "ROT-BoosterTank-Integral");
        Check(Calculator.Assign(catalog, parts, tank.Key, 1).Count == 4, "One tank assignment adds its four symmetry counterparts only.");
        Check(parts.Count(p => p.StageNumber == 1) == 4, "Selecting a booster tank never auto-adds engines or fins.");
        var enginePart = parts.First(p => p.InternalName == "ROE-RD107");
        Check(Calculator.Assign(catalog, parts, enginePart.Key, 1).Count == 4, "Four RD-107 engines are assigned by actual craft symmetry.");
        var fin = parts.First(p => p.InternalName == "basicFin");
        Check(Calculator.Assign(catalog, parts, fin.Key, 1).Count == 4, "Four fins are assigned by actual craft symmetry.");
        catalog.IncludeSymmetry = false;
        foreach (var part in parts.Where(p => p.StageNumber == 0))
        {
            // Explicit fixture choices model user input, not addon stage inference.
            var key = part.Key;
            int number;
            if (key == "proceduralAvionics_4289275674" || key == "ROT-GenericTank-Integral_4289493312" ||
                part.InternalName == "ROE-RD108" || part.InternalName == "RSBTrussBase") number = 2;
            else if (key == "proceduralAvionics_4291262524" || part.InternalName.StartsWith("ROS-StaticSolarPanel", StringComparison.Ordinal) ||
                part.InternalName == "longAntenna") number = 4;
            else if (part.InternalName.StartsWith("KzProcFairingSide1", StringComparison.Ordinal)) number = 5;
            else if (part.InternalName.StartsWith("AM-MLP", StringComparison.Ordinal) ||
                part.InternalName.StartsWith("AM.MLP", StringComparison.Ordinal)) number = 6;
            else number = 3;
            Calculator.Assign(catalog, parts, key, number);
        }
        }
        var reports = catalog.Stages.Select(s => Calculator.Calculate(s, parts)).ToArray();
        if (isR5) CheckR5(reports);
        else
        {
        Check(reports.Select(r => r.PartCount).SequenceEqual(new[] { 12, 4, 17, 10, 2, 4 }), "All 49 R7 parts have the intended explicit assignments.");
        Near(reports[0].PropellantKg, 165568.9625659425, .002, "Booster propellant includes HTP.");
        Near(reports[1].PropellantKg, 108226.33484604002, .002, "Core propellant mass comes from the actual craft.");
        Near(reports[1].StructuralKg.Value, 6122.78527, .02, "Core structural mass includes the RealFuels engine prefab mass.");
        Near(reports[2].StructuralKg.Value, 677.68920241, .02, "Upper stage mass includes default-prefab RF and RCS tech-level mass plus the saved deltas.");
        Check(reports[0].StructuralKg > 10000, "All four booster engine masses are present in the offline fixture.");
        Near(reports[2].PropellantKg, 3644.017733115161, .002, "Upper propellant mass comes from the actual craft.");
        Near(reports[2].Resources.Single(r => r.Name == "NitrousOxide").MassKg, 159.8130688, .001, "Upper RCS stock remains separately accounted.");
        Near(reports[3].StructuralKg.Value, 207.85344817, .02, "The probe does not become part of the upper stage dry mass.");
        Check(reports[0].Engines.Count == 4 && Export.Groups(reports[0]).Single().Count == 4, "Identical RD-107 engines aggregate without changing Isp.");
        }
        foreach (var report in reports)
        {
            Near(report.WetKg.Value, report.StructuralKg.Value + report.Resources.Sum(r => r.MassKg), 1e-7, "Stage mass is conserved.");
            foreach (var engine in report.Engines)
            {
                Check(engine.Supported, "The fixture engine has a supported constant-flow pressure curve.");
                foreach (var point in engine.Points)
                {
                    Near(point.ThrustKN * 1000, 9.80665 * point.FlowKgS * point.LvdIsp, 1e-8, "LVD thrust, full mass flow and Isp are consistent.");
                    if (engine.Propellants.Any(p => p.IgnoreForIsp && p.DensityTonnes > 0 && p.Ratio > 0))
                        Check(point.LvdIsp < point.NominalIsp, "Auxiliary ignoreForIsp mass is included in the LVD effective Isp.");
                    else Near(point.LvdIsp, point.NominalIsp, 1e-8, "Without ignored massive propellants the nominal and LVD Isp agree.");
                }
            }
            var prefix = Path.Combine(output, "stage_" + report.Stage.Number);
            File.WriteAllText(prefix + ".txt", Export.TextReport(report));
            File.WriteAllText(prefix + ".csv", Export.CsvReport(report));
            var json = Export.JsonReport(report);
            new JavaScriptSerializer().DeserializeObject(json);
            File.WriteAllText(prefix + ".json", json);
            Console.WriteLine("Stage " + report.Stage.Number + " " + report.Stage.Name +
                ": parts=" + report.PartCount + " structural_t=" + (report.StructuralKg / 1000).Value.ToString("F9", CultureInfo.InvariantCulture) +
                " propellant_t=" + (report.PropellantKg / 1000).ToString("F9", CultureInfo.InvariantCulture) +
                " lvd_dry_t=" + (report.LvdDryKg / 1000).Value.ToString("F9", CultureInfo.InvariantCulture));
        }
        Near(reports.Sum(r => r.WetKg.Value), parts.Sum(p => p.DryKg.Value + p.Resources.Sum(r => r.MassKg)), 1e-6,
            "Every physical craft part is accounted for exactly once.");
        var vesselPrefix = Path.Combine(output, Export.FileStem(craftName, DateTime.UtcNow));
        File.WriteAllText(vesselPrefix + ".txt", Export.VesselTextReport(craftName, reports));
        File.WriteAllText(vesselPrefix + ".csv", Export.VesselCsvReport(craftName, reports));
        var vesselJson = Export.VesselJsonReport(craftName, reports);
        File.WriteAllText(vesselPrefix + ".json", vesselJson);
        var vesselData = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(vesselJson);
        var exportedStages = ((System.Collections.IEnumerable)vesselData["stages"]).Cast<Dictionary<string, object>>().ToArray();
        Check(exportedStages.Length == reports.Length, "The craft export includes every defined stage.");
        Near(exportedStages.Sum(s => Convert.ToDouble(s["wetMassKg"], CultureInfo.InvariantCulture)),
            parts.Sum(p => p.DryKg.Value + p.Resources.Sum(r => r.MassKg)), 1e-6,
            "The combined vessel JSON preserves the full craft mass without double counting.");
        var assignedCopy = Path.Combine(output, Path.GetFileNameWithoutExtension(source) + ".assigned.craft");
        foreach (var node in nodes)
        {
            var data = parts.Single(p => p.Key == node.GetValue("part"));
            var module = node.GetNodes("MODULE").FirstOrDefault(n => n.GetValue("name") == "LVDStagePart")
                ?? node.AddNode("MODULE");
            module.SetValue("name", "LVDStagePart", true);
            Persistence.SavePart(module, data.StageNumber, catalog);
        }
        Check(craft.Save(assignedCopy), "The annotated craft copy was saved.");
        var roundTrip = ConfigNode.Load(assignedCopy);
        foreach (var node in roundTrip.GetNodes("PART"))
        {
            var module = node.GetNodes("MODULE").Single(n => n.GetValue("name") == "LVDStagePart");
            var state = Persistence.LoadPart(module);
            var loaded = state.Catalog;
            Check(loaded.CatalogId == catalog.CatalogId && loaded.NextNumber == catalog.NextNumber &&
                loaded.Stages.Count == catalog.Stages.Count,
                "Catalog metadata survives the actual KSP craft parser and serializer.");
            Check(loaded.CanAssign(state.Number) && state.Number == parts.Single(p => p.Key == node.GetValue("part")).StageNumber,
                "Each exact part assignment survives craft round trip.");
        }
        SaveGameRoundTrip(source, output, catalog);
        Check(before == Hash(source), "The original craft file remains byte-for-byte unchanged.");
        File.WriteAllText(Path.Combine(output, "summary.json"), new JavaScriptSerializer().Serialize(new {
            sourceFile = source, sourceSha256 = before, profile = craftName, partCount = parts.Count, checks,
            scope = "Offline actual craft and installed ModuleManager cache; no live VAB or flight test.",
            stagePartCounts = reports.Select(r => r.PartCount).ToArray(),
            massSource = "Installed default prefab config including RealFuels mass/config/tech-level factors plus saved craft modMass; no runtime Unity objects.",
            totalAssignedMassKg = reports.Sum(r => r.WetKg.Value), originalCraftUnchanged = true
        }));
        Console.WriteLine("Passed " + checks + " checks against the original craft, installed definitions and KSP ConfigNode round trip.");
    }

    private static void ConfigureR5(StageCatalog catalog, List<PartData> parts)
    {
        foreach (var name in new[] { "Boosters", "Core", "Upper", "Fairing", "LaunchEquipment" }) catalog.Create(name);
        var tank = parts.First(p => p.InternalName == "ROT-BoosterTank-Separate");
        Check(Calculator.Assign(catalog, parts, tank.Key, 1).Count == 2, "R5 tank selection includes exactly two symmetric tanks.");
        Check(parts.Count(p => p.StageNumber == 1) == 2, "R5 tank selection does not automatically assign children.");
        var engine = parts.First(p => p.InternalName == "ROE-RD200");
        Check(Calculator.Assign(catalog, parts, engine.Key, 1).Count == 2, "R5 engine selection includes exactly two symmetric RD-200 engines.");
        catalog.IncludeSymmetry = false;
        foreach (var part in parts.Where(p => p.StageNumber == 0))
        {
            // Explicit test assignments are independent of the KSP staging column.
            var core = part.Key == "SSTUHollowRing.Interstage_4291223432" ||
                part.Key == "proceduralAvionics_4291232618" ||
                part.Key == "ROT-GenericTank-Separate_4291217534" ||
                part.InternalName == "ROE-RD100" || part.InternalName == "km.smart.alt.low" ||
                part.InternalName.StartsWith("conformaldecals-", StringComparison.Ordinal);
            var number = core ? 2 :
                part.InternalName.StartsWith("KzProcFairingSide1", StringComparison.Ordinal) ? 4 :
                part.InternalName.StartsWith("AM.MLP", StringComparison.Ordinal) ? 5 : 3;
            Calculator.Assign(catalog, parts, part.Key, number);
        }
    }

    private static void CheckR5(StageReport[] reports)
    {
        Check(reports.Select(r => r.PartCount).SequenceEqual(new[] { 4, 26, 16, 4, 3 }),
            "All 53 R5 parts have the intended explicit assignments.");
        Near(reports[0].PropellantKg, 6287.686479111925, .002, "R5 booster propellant includes AK20, kerosene and HTP.");
        Near(reports[0].Resources.Single(r => r.Name == "AK20").MassKg, 4911.511837980989, .002, "AK20 mass is preserved.");
        Near(reports[1].PropellantKg, 16691.8922294649, .002, "R5 core uses the actual Ethanol90 mixture supply.");
        Near(reports[2].PropellantKg, 1791.6279872128248, .002, "Both upper-stage fuel-bearing parts are included.");
        Near(reports[2].Resources.Single(r => r.Name == "Nitrogen").MassKg, 30.2231592, .001,
            "R5 upper RCS nitrogen remains separate from the main engine propellants.");
        Check(reports[0].Engines.Count == 2 && Export.Groups(reports[0]).Single().Count == 2,
            "Two identical RD-200 engines form one group.");
        Check(reports[1].Engines.Single().Configuration == "RD-103" &&
            reports[2].Engines.Single().Configuration == "XLR35-RM-1", "The R5 saved active engine configurations are selected.");
        Check(reports[1].PartCount == 26 && reports[1].StructuralKg > 0,
            "Avionics, decals and smart parts remain included in their explicitly selected stage.");
    }

    private static void BasicModel(bool includePersistence = true)
    {
        var catalog = new StageCatalog(); var first = catalog.Create("First"); var second = catalog.Create("Second");
        catalog.Stages.Remove(first); var third = catalog.Create("Third");
        Check(second.Number == 2 && third.Number == 3, "Deleted IDs are never reused or renumbered.");
        third.Name = "Renamed"; Check(third.Number == 3, "Renaming retains the stage number.");
        var parts = new List<PartData> { new PartData { Key = "a", DryKg = 2 }, new PartData { Key = "b", DryKg = 3 } };
        parts[0].Symmetry.Add("b"); parts[1].Symmetry.Add("a");
        catalog.IncludeSymmetry = false; Calculator.Assign(catalog, parts, "a", 2);
        Check(parts[1].StageNumber == 0, "Symmetry off only changes the chosen physical part.");
        bool rejected = false; try { Calculator.Assign(catalog, parts, "a", 99); } catch (ArgumentException) { rejected = true; }
        Check(rejected && parts[0].StageNumber == 2, "Invalid IDs preserve the previous assignment.");
        catalog.IncludeSymmetry = true; Calculator.Assign(catalog, parts, "a", 3);
        Check(Calculator.Calculate(second, parts).PartCount == 0 && Calculator.Calculate(third, parts).PartCount == 2,
            "Moving symmetric parts never duplicates their mass.");
        Calculator.Assign(catalog, parts, "a", 0);
        Check(parts.All(p => p.StageNumber == 0), "Zero removes assignments.");
        parts[0].StageNumber = 2; parts[0].DryKg = null;
        Check(Calculator.Calculate(second, parts).WetKg == null, "Missing mass remains unknown.");
        parts[0].DryKg = 2;
        parts[0].Resources.Add(new StageResourceData { Name = "Fuel", DensityTonnes = .001, Amount = 5, Capacity = 10, FlowEnabled = false });
        second.ResourceRules["Fuel"] = ResourceTreatment.Propellant;
        var report = Calculator.Calculate(second, parts);
        Check(report.PropellantKg == 5 && report.Warnings.Contains("DisabledResource"), "Disabled fuel is visible rather than silently removed.");
        second.ResourceRules["Fuel"] = ResourceTreatment.Retained;
        report = Calculator.Calculate(second, parts);
        Check(report.LvdDryKg == 7 && report.PropellantKg == 0, "Retained resources are counted exactly once.");
        if (!includePersistence) return;
        var node = Persistence.Save(catalog);
        var loaded = Persistence.Load(node);
        Check(loaded.NextNumber == 4 && loaded.Stages[1].Name == "Renamed" &&
            loaded.Find(2).ResourceRules["Fuel"] == ResourceTreatment.Retained, "Catalog and resource treatments round trip.");
    }
    private static void Bindings(string plugin)
    {
        var assembly = Assembly.LoadFrom(plugin);
        Check(!assembly.GetReferencedAssemblies().Any(a => a.Name == "RealFuels" || a.Name == "System.Web.Extensions"),
            "The plugin has no optional-mod or unavailable JSON dependency.");
        var type = assembly.GetType("LVDStageBuilder.LVDStagePart", true);
        var field = type.GetField("stageNumber");
        var control = field.GetCustomAttributesData().Single(a => a.AttributeType.Name == "UI_FloatEdit");
        Check(control.NamedArguments.Any(a => a.MemberName == "incrementSlide" && (float)a.TypedValue.Value == 1),
            "The PAW editor uses integer slide increments.");
        var persisted = field.GetCustomAttributesData().Single(a => a.AttributeType.Name == "KSPField");
        Check(persisted.NamedArguments.Any(a => a.MemberName == "isPersistant" && (bool)a.TypedValue.Value),
            "The part stage number persists in the craft.");
    }
    private static void EngineAndExportChecks(bool includePersistence = true)
    {
        var catalog = new StageCatalog();
        var stage = catalog.Create("Example \"quoted\" name");
        var engine = new EngineData { PartKey = "a", Configuration = "ConstantFlow", EngineId = "Engine" };
        engine.Propellants.Add(new PropellantData { Name = "Fuel", Ratio = .38, DensityTonnes = .0008 });
        engine.Propellants.Add(new PropellantData { Name = "Oxidizer", Ratio = .62, DensityTonnes = .00114 });
        engine.Propellants.Add(new PropellantData { Name = "Auxiliary", Ratio = .0195, DensityTonnes = .00143, IgnoreForIsp = true });
        engine.AddPoint(0, 300, 100); engine.AddPoint(101.325, 240, 100);
        var vacuum = engine.Points[0]; var sea = engine.Points[1];
        Check(vacuum.FlowKgS > 100 && vacuum.LvdIsp < 300, "Auxiliary propellant increases full mass flow and lowers LVD Isp.");
        Near(sea.ThrustKN / vacuum.ThrustKN, .8, 1e-12, "Constant-flow pressure thrust follows nominal Isp.");
        Near(sea.FlowKgS, vacuum.FlowKgS, 1e-12, "Pressure does not change constant engine mass flow.");
        var part = new PartData { Key = "a", StageNumber = stage.Number, DryKg = 10 };
        part.Engines.Add(engine);
        part.Resources.Add(new StageResourceData { Name = "Fuel", Amount = 100, Capacity = 200, DensityTonnes = .0008 });
        var second = new PartData { Key = "b", StageNumber = stage.Number, DryKg = 10 };
        second.Engines.Add(engine);
        var report = Calculator.Calculate(stage, new[] { part, second });
        var grouped = Export.Groups(report).Single();
        Check(grouped.Count == 2, "Identical engines aggregate.");
        var serializer = new JavaScriptSerializer();
        var json = serializer.Deserialize<Dictionary<string, object>>(Export.JsonReport(report));
        Check((string)json["name"] == stage.Name, "JSON safely round trips names containing quotes.");
        Check(Export.CsvReport(report).Contains("\"\"quoted\"\""), "CSV safely quotes user stage names.");
        var other = new EngineData { Configuration = "Other", EngineId = "Engine" };
        second.Engines.Clear(); second.Engines.Add(other);
        report = Calculator.Calculate(stage, new[] { part, second });
        Check(Export.Groups(report).Count() == 2, "Different or incomplete engines are not combined.");
        Check(report.Warnings.Contains("UnsupportedEngine"), "Incomplete engines are explicitly flagged.");
        Check(Export.JsonReport(report).Contains("\"points\":null"), "Unsupported engine curves are not exported as usable LVD data.");
        var removed = catalog.Create("Removed");
        catalog.Stages.Remove(removed);
        var upper = catalog.Create(stage.Name);
        var empty = catalog.Create("Empty");
        var upperPart = new PartData { Key = "upper", StageNumber = upper.Number, DryKg = 37 };
        var reports = new[] { report, Calculator.Calculate(upper, new[] { upperPart }),
            Calculator.Calculate(empty, new PartData[0]) };
        const string vesselName = "Vessel, \"quoted\"";
        var vessel = serializer.Deserialize<Dictionary<string, object>>(Export.VesselJsonReport(vesselName, reports));
        var stages = ((System.Collections.IEnumerable)vessel["stages"]).Cast<Dictionary<string, object>>().ToArray();
        Check((string)vessel["vesselName"] == vesselName && (int)vessel["stageCount"] == 3,
            "Combined JSON preserves the vessel name and stage count.");
        Check(stages.Select(s => (int)s["stageNumber"]).SequenceEqual(new[] { 1, 3, 4 }),
            "Combined JSON preserves stable stage numbers, including numbering gaps.");
        Check((string)stages[0]["name"] == (string)stages[1]["name"] && (int)stages[1]["structuralMassKg"] == 37,
            "Duplicate stage names remain distinct and retain their own masses.");
        Check(((System.Collections.IEnumerable)stages[2]["warnings"]).Cast<string>().Contains("EmptyStage"),
            "Empty defined stages remain visible with their warning in the vessel export.");
        var vesselCsv = Export.VesselCsvReport(vesselName, reports);
        var lines = vesselCsv.TrimEnd('\n').Split('\n');
        Check(lines[0] == "vessel_name,stage_number,section,key,value,unit" &&
            lines.Skip(1).All(line => line.StartsWith("\"Vessel, \"\"quoted\"\"\",", StringComparison.Ordinal)),
            "Combined CSV has one header and correctly escaped vessel names on every row.");
        Check(new[] { 1, 3, 4 }.All(n => lines.Any(line => line.Contains("," + n + ",\"stage\",\"name\","))),
            "Combined CSV includes every defined stage despite duplicate names.");
        var vesselText = Export.VesselTextReport(vesselName, reports);
        Check(vesselText.Contains("Vessel: " + vesselName) && vesselText.Contains("Stage 3: " + upper.Name) &&
            vesselText.Contains("Stage 4: Empty"), "Text export identifies the vessel and separates stage sections.");
        var stamp = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        Check(Export.FileStem("R7-Base Luna-1", stamp) == "R7-Base Luna-1_lvd_20261130T120000000Z",
            "Vessel filenames follow the requested name, lvd and UTC timestamp template.");
        Check(Export.FileStem("R-5", stamp) != Export.FileStem("R7-Base Luna-1", stamp),
            "Different vessels do not share a filename for the same timestamp.");
        Check(Export.FileStem(" A/B:C*? ", stamp).StartsWith("A_B_C___lvd_", StringComparison.Ordinal) &&
            Export.FileStem(null, stamp).StartsWith("ship_lvd_", StringComparison.Ordinal),
            "Vessel filenames sanitize Windows characters and handle missing names.");
        Check(Export.FileStem("\u041b\u0443\u043d\u0430", stamp).StartsWith("\u041b\u0443\u043d\u0430_lvd_", StringComparison.Ordinal),
            "Vessel filenames preserve Cyrillic names.");
        Check(Export.FileStem(new string('a', 63) + char.ConvertFromUtf32(0x1f680), stamp).StartsWith(
            new string('a', 63) + "_lvd_", StringComparison.Ordinal), "Long vessel names are truncated without splitting surrogate pairs.");
        if (!includePersistence) return;
        var path = Path.Combine(Path.GetTempPath(), "lvd-stage-catalog-" + Guid.NewGuid().ToString("N") + ".cfg");
        try
        {
            var root = new ConfigNode(); root.AddNode(Persistence.Save(catalog));
            Check(root.Save(path), "The real KSP ConfigNode writes catalog metadata.");
            var loaded = Persistence.Load(ConfigNode.Load(path).GetNode(Persistence.NodeName));
            Check(loaded.CatalogId == catalog.CatalogId && loaded.Stages[0].Name == stage.Name,
                "The real KSP ConfigNode reloads catalog identity and names.");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void StorageAndViewChecks()
    {
        var catalog = new StageCatalog();
        var stage = catalog.Create("Saved stage");
        stage.ResourceRules["Auxiliary"] = ResourceTreatment.Retained;
        catalog.IncludeSymmetry = false;
        var module = new ConfigNode("MODULE");
        module.AddValue("name", "LVDStagePart");
        module.AddValue("unrelated", "keep");
        Persistence.SavePart(module, stage.Number, catalog);
        Persistence.SavePart(module, stage.Number, catalog);
        Check(module.GetValues("stageNumber").Length == 1 && module.GetNodes(Persistence.NodeName).Length == 1,
            "Repeated standard part saves never duplicate fields or catalog nodes.");
        var loaded = Persistence.LoadPart(module);
        Check(loaded.Number == 1 && loaded.Catalog.NextNumber == 2 && !loaded.Catalog.IncludeSymmetry &&
            loaded.Catalog.Find(1).ResourceRules["Auxiliary"] == ResourceTreatment.Retained &&
            module.GetValue("unrelated") == "keep", "Standard part persistence restores all user data without removing unrelated fields.");
        var legacy = Persistence.LoadPart(new ConfigNode("MODULE"));
        Check(legacy.Number == 0 && legacy.Catalog == null, "Old craft parts load without invented assignments or catalogs.");
        var foreign = new StageCatalog { Revision = 1000 };
        foreign.Create("Imported");
        Check(ReferenceEquals(Persistence.RestoreCatalog(catalog, new[] { foreign, catalog }), catalog),
            "The craft root catalog wins over a newer imported subassembly catalog.");
        Check(ReferenceEquals(Persistence.RestoreCatalog(null, new[] { foreign, catalog, catalog }), catalog),
            "Changing the root restores the dominant catalog copies.");
        var oldSnapshot = Persistence.Load(Persistence.Save(catalog));
        catalog.Create("Later stage");
        Check(Persistence.RestoreCatalog(oldSnapshot, new[] { catalog }).NextNumber == 2,
            "Restoring an older root snapshot does not overwrite undo state with newer copies.");
        catalog.Stages.Remove(stage);
        var removed = Persistence.LoadPart(SavedModule(catalog, 0));
        Check(removed.Number == 0 && removed.Catalog.NextNumber == 3 && removed.Catalog.Find(1) == null,
            "Deletion and zero assignment survive a standard part save.");
        var index = new EditorViewIndex();
        var memberships = new List<Membership>();
        var viewCatalog = new StageCatalog();
        for (int i = 0; i < 100; i++) viewCatalog.Create("Stage " + i);
        for (int i = 0; i < 1000; i++) memberships.Add(new Membership { Number = i % 100 + 1, Title = "Part" });
        var timer = Stopwatch.StartNew();
        index.Rebuild(viewCatalog, memberships);
        var correct = true;
        for (int i = 0; i < 10000; i++) correct &= index.Find(i % 100 + 1).PartCount == 10;
        Check(correct, "Cached stage lookup retains correct membership counts.");
        timer.Stop();
        Check(index.RebuildCount == 1 && index.AssignedCount == 1000 && index.PartCount == 1000,
            "Unchanged UI queries do not rebuild or regroup the craft.");
        memberships[0].Number = 0;
        index.Rebuild(viewCatalog, memberships);
        Check(index.AssignedCount == 999 && index.Find(1).PartCount == 9, "Changing an assignment refreshes cached counts.");
        Console.WriteLine("View cache: 1000 parts, 100 stages, 10000 reads, one initial rebuild; elapsed_ms=" +
            timer.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture));
    }

    private static ConfigNode SavedModule(StageCatalog catalog, int number)
    {
        var node = new ConfigNode("MODULE");
        node.AddValue("name", "LVDStagePart");
        Persistence.SavePart(node, number, catalog);
        return node;
    }

    private static void WindowGeometryChecks()
    {
        var resized = new WindowBox(20, 20, 780, 520);
        var fitted = WindowGeometry.Fit(resized, 1920, 1080);
        Near(fitted.Width, 780, .001, "A frame must preserve the user-selected width.");
        Near(fitted.Height, 520, .001, "A frame must preserve the user-selected height.");
        var enlarged = WindowGeometry.Resize(fitted, 200, 100, 1920, 1080);
        Near(enlarged.Width, 980, .001, "Dragging the corner increases width.");
        Near(enlarged.Height, 620, .001, "Dragging the corner increases height.");
        var shrunk = WindowGeometry.Resize(fitted, -10000, -10000, 1920, 1080);
        Check(shrunk.Width >= WindowGeometry.MinimumWidth && shrunk.Height >= WindowGeometry.MinimumHeight,
            "Shrinking preserves usable minimum dimensions.");
        foreach (var screen in new[] { new[] { 800, 600 }, new[] { 1024, 768 },
            new[] { 1280, 720 }, new[] { 1920, 1080 }, new[] { 2560, 1440 } })
        foreach (var footer in new[] { 22, 48, 96, 180 })
        {
            var bounds = WindowGeometry.Fit(new WindowBox(900, 700, 1000, 690), screen[0], screen[1]);
            Check(bounds.X >= 0 && bounds.Y >= 0 && bounds.Right <= screen[0] && bounds.Bottom <= screen[1],
                "Window chrome remains inside the game screen.");
            var areas = WindowGeometry.Areas(bounds.Width, bounds.Height, footer);
            foreach (var area in new[] { areas.Header, areas.Stages, areas.Content, areas.Footer, areas.ResizeGrip })
                Check(area.X >= 0 && area.Y >= 0 && area.Width > 0 && area.Height > 0 &&
                    area.Right <= bounds.Width && area.Bottom <= bounds.Height,
                    "Every viewport and resize grip remains inside the explicit window bounds.");
            Check(areas.Content.Bottom < areas.Footer.Y && areas.Stages.Bottom < areas.Footer.Y,
                "A wrapped status footer cannot cover either scroll viewport.");
            foreach (var contentHeight in new[] { 500f, 2000f, 10000f })
            {
                var endScroll = Math.Max(0, contentHeight - areas.Content.Height);
                var finalRowBottom = areas.Content.Y + contentHeight - endScroll;
                Check(finalRowBottom <= areas.Content.Bottom + .001 &&
                    finalRowBottom <= bounds.Height, "The bottom of a long report is reachable inside the visible viewport.");
            }
            var edgeResize = WindowGeometry.Resize(bounds, 10000, 10000, screen[0], screen[1]);
            Check(edgeResize.Right <= screen[0] && edgeResize.Bottom <= screen[1],
                "Resizing cannot move the lower-right corner beyond the screen.");
        }
    }

    private static void SaveGameRoundTrip(string craftPath, string output, StageCatalog catalog)
    {
        var saveDirectory = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(craftPath)));
        var source = Path.Combine(saveDirectory, "persistent.sfs");
        Check(File.Exists(source), "The R7 career save exists for the standard save-format check.");
        var before = Hash(source);
        var save = ConfigNode.Load(source);
        var game = save.GetNode("GAME") ?? save;
        var vessels = game.GetNode("FLIGHTSTATE").GetNodes("VESSEL");
        var vessel = vessels.FirstOrDefault(n => n.GetValue("name") == "R7-Base Luna-1") ??
            vessels.FirstOrDefault(n => (n.GetValue("name") ?? "").StartsWith("R7-Base ", StringComparison.Ordinal)) ??
            vessels.FirstOrDefault(n => n.GetNodes("PART").Length > 0);
        Check(vessel != null, "The actual career save contains a vessel for the standard save-format test.");
        var savedParts = vessel.GetNodes("PART");
        Check(savedParts.Length > 0, "The saved R7 vessel has physical parts.");
        for (int i = 0; i < savedParts.Length; i++)
        {
            var part = savedParts[i];
            var module = part.GetNodes("MODULE").FirstOrDefault(n => n.GetValue("name") == "LVDStagePart")
                ?? part.AddNode("MODULE");
            module.SetValue("name", "LVDStagePart", true);
            Persistence.SavePart(module, i % catalog.Stages.Count + 1, catalog);
        }
        var path = Path.Combine(output, Path.GetFileNameWithoutExtension(craftPath) + ".persistence-test.sfs");
        Check(save.Save(path), "A separate standard career-save test copy is written.");
        var reloaded = ConfigNode.Load(path);
        var reloadedGame = reloaded.GetNode("GAME") ?? reloaded;
        var copy = reloadedGame.GetNode("FLIGHTSTATE").GetNodes("VESSEL").Single(n =>
            n.GetValue("pid") == vessel.GetValue("pid"));
        Check(copy.GetNodes("PART").Length == savedParts.Length, "Saving mod data preserves the vessel part count.");
        for (int i = 0; i < savedParts.Length; i++)
        {
            var module = copy.GetNodes("PART")[i].GetNodes("MODULE").Single(n => n.GetValue("name") == "LVDStagePart");
            var state = Persistence.LoadPart(module);
            Check(state.Number == i % catalog.Stages.Count + 1 && state.Catalog.CatalogId == catalog.CatalogId &&
                state.Catalog.Stages.Count == catalog.Stages.Count && state.Catalog.NextNumber == catalog.NextNumber,
                "Standard career-save loading restores each part assignment and the shared catalog.");
        }
        Check(before == Hash(source), "The original career save remains unchanged.");
        Console.WriteLine("Standard save round trip: " + savedParts.Length + " part modules on " +
            vessel.GetValue("name") + " restored from a separate .sfs copy. Input craft is tested separately.");
    }
}
