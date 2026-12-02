using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LVDStageBuilder
{
    public static class Export
    {
        public static string FileStem(string shipName, DateTime timestampUtc)
        {
            // Use the Windows rules explicitly, including when building on macOS
            // and exporting to a Windows game folder over SMB.
            const string invalid = "<>:\"/\\|?*";
            var safe = new StringBuilder();
            foreach (var character in (shipName ?? "").Trim())
                safe.Append(char.IsControl(character) || invalid.IndexOf(character) >= 0 ? '_' : character);
            var prefix = safe.ToString().TrimEnd(' ', '.');
            if (prefix.Length > 64)
            {
                prefix = prefix.Substring(0, 64);
                if (char.IsHighSurrogate(prefix[prefix.Length - 1])) prefix = prefix.Substring(0, prefix.Length - 1);
                prefix = prefix.TrimEnd(' ', '.');
            }
            if (string.IsNullOrWhiteSpace(prefix)) prefix = "ship";
            return prefix + "_lvd_" +
                timestampUtc.ToUniversalTime().ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        }

        public sealed class EngineGroup
        {
            public EngineData Engine;
            public int Count;
        }
        public static IEnumerable<EngineGroup> Groups(StageReport report)
        {
            // A config label alone does not establish equivalence.
            return report.Engines.GroupBy(e => e.Configuration + "|" + e.EngineId + "|" +
                e.MinimumThrottle.ToString("R", CultureInfo.InvariantCulture) + "|" +
                e.MaximumThrottle.ToString("R", CultureInfo.InvariantCulture) + "|" + e.Supported + "|" +
                string.Join(";", e.Propellants.Select(p => p.Name + ":" + N(p.Ratio) + ":" + N(p.DensityTonnes) + ":" + p.IgnoreForIsp)) + "|" +
                string.Join(";", e.Points.Select(p => N(p.PressureKPa) + ":" + N(p.ThrustKN) + ":" + N(p.FlowKgS) + ":" + N(p.NominalIsp))))
                .Select(g => new EngineGroup { Engine = g.First(), Count = g.Count() });
        }
        private static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        private static string N(double? value) => value.HasValue ? N(value.Value) : "unknown";
        private static string Csv(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

        public static string CsvReport(StageReport report)
        {
            var b = new StringBuilder("stage_number,section,key,value,unit\n");
            AppendCsvRows(b, report, "");
            return b.ToString();
        }

        public static string VesselCsvReport(string vesselName, IEnumerable<StageReport> reports)
        {
            var b = new StringBuilder("vessel_name,stage_number,section,key,value,unit\n");
            var prefix = Csv(vesselName) + ",";
            foreach (var report in reports) AppendCsvRows(b, report, prefix);
            return b.ToString();
        }

        private static void AppendCsvRows(StringBuilder b, StageReport report, string prefix)
        {
            Action<string, string, string, string> row = (section, key, value, unit) =>
                b.Append(prefix).Append(report.Stage.Number).Append(',').Append(Csv(section)).Append(',').Append(Csv(key))
                    .Append(',').Append(Csv(value)).Append(',').Append(Csv(unit)).Append('\n');
            row("stage", "name", report.Stage.Name, "");
            row("mass", "structural_mass", N(report.StructuralKg / 1000), "t");
            row("mass", "retained_resource_mass", N(report.RetainedKg / 1000), "t");
            row("mass", "lvd_dry_mass", N(report.LvdDryKg / 1000), "t");
            row("mass", "lvd_tank_initial_mass", N(report.PropellantKg / 1000), "t");
            row("mass", "wet_mass", N(report.WetKg / 1000), "t");
            foreach (var resource in report.Resources)
            {
                row("resource", resource.Name + ".amount", N(resource.Amount), "units");
                row("resource", resource.Name + ".capacity", N(resource.Capacity), "units");
                row("resource", resource.Name + ".mass", N(resource.MassKg / 1000), "t");
                row("resource", resource.Name + ".capacity_mass", N(resource.CapacityKg / 1000), "t");
                row("resource", resource.Name + ".enabled_mass", N(resource.EnabledMassKg / 1000), "t");
                row("resource", resource.Name + ".density", N(resource.DensityKgPerUnit), "kg/unit");
                row("resource", resource.Name + ".treatment", resource.IsPropellant ? "Propellant" : "Retained", "");
            }
            int index = 0;
            foreach (var group in Groups(report))
            {
                var engine = group.Engine;
                var key = "engine_" + (++index) + "." + engine.Configuration;
                row("engine", key + ".count", group.Count.ToString(CultureInfo.InvariantCulture), "");
                row("engine", key + ".supported", engine.Ready.ToString(), "");
                row("engine", key + ".min_throttle", N(engine.MinimumThrottle * 100), "%");
                row("engine", key + ".max_throttle", N(engine.MaximumThrottle * 100), "%");
                row("engine", key + ".thrust_limiter", N(engine.ThrustLimiter * 100), "%");
                if (engine.Ready)
                    foreach (var point in engine.Points)
                    {
                        var pointKey = key + ".pressure_" + N(point.PressureKPa);
                        row("engine", pointKey + ".thrust", N(point.ThrustKN * group.Count), "kN");
                        row("engine", pointKey + ".total_mass_flow", N(point.FlowKgS * group.Count), "kg/s");
                        row("engine", pointKey + ".nominal_isp", N(point.NominalIsp), "s");
                        row("engine", pointKey + ".lvd_isp", N(point.LvdIsp), "s");
                    }
                foreach (var propellant in engine.Propellants)
                    row("engine", key + ".mixture." + propellant.Name, N(propellant.Ratio), "volume_ratio");
            }
            foreach (var warning in report.Warnings) row("warning", warning, "true", "");
            row("warning", "FeedConnectionsNotValidated", "true", "");
            row("warning", "IgnitionTransientNotMeasured", "true", "");
        }

        private const string TextHeader = "LVD Stage Builder 0.1.4\n" +
                "Mass scope: assigned parts only. Upper stages are not added.\n" +
                "LVD Dry Mass includes retained resources; structural mass is listed separately.\n" +
                "LVD Isp uses ALL propellant mass flow, including ignoreForIsp components.\n" +
                "A single lumped LVD tank is valid only for compatible, connected supplies.\n" +
                "Fuel connections and ignition transients require independent validation.\n\n";

        public static string TextReport(StageReport report) => TextHeader + CsvReport(report);

        public static string VesselTextReport(string vesselName, IEnumerable<StageReport> reports)
        {
            var b = new StringBuilder(TextHeader).Append("Vessel: ").Append(vesselName).Append('\n');
            foreach (var report in reports)
                b.Append("\nStage ").Append(report.Stage.Number).Append(": ").Append(report.Stage.Name)
                    .Append('\n').Append(CsvReport(report));
            return b.ToString();
        }

        public static string JsonReport(StageReport report) => Json.Encode(StagePayload(report));

        public static string VesselJsonReport(string vesselName, IEnumerable<StageReport> reports)
        {
            var stages = reports.Select(StagePayload).ToArray();
            return Json.Encode(new { schemaVersion = 2, vesselName, stageCount = stages.Length, stages });
        }

        private static object StagePayload(StageReport report)
        {
            return new {
                schemaVersion = 1, stageNumber = report.Stage.Number, name = report.Stage.Name,
                partCount = report.PartCount, structuralMassKg = report.StructuralKg,
                retainedResourceMassKg = report.RetainedKg, lvdDryMassKg = report.LvdDryKg,
                propellantMassKg = report.PropellantKg, wetMassKg = report.WetKg,
                resources = report.Resources, engines = Groups(report).Select(g => new {
                    configuration = g.Engine.Configuration, count = g.Count,
                    minimumThrottle = g.Engine.MinimumThrottle, maximumThrottle = g.Engine.MaximumThrottle,
                    thrustLimiter = g.Engine.ThrustLimiter,
                    supported = g.Engine.Ready, warning = g.Engine.Warning,
                    propellants = g.Engine.Propellants,
                    points = g.Engine.Ready ? g.Engine.Points.Select(p => new {
                        pressureKPa = p.PressureKPa, thrustKN = p.ThrustKN * g.Count,
                        totalMassFlowKgS = p.FlowKgS * g.Count, nominalIspS = p.NominalIsp, lvdIspS = p.LvdIsp
                    }).ToArray() : null
                }).ToArray(), warnings = report.Warnings,
                fuelConnectionsValidated = false, ignitionTransientsMeasured = false
            };
        }
    }
}
