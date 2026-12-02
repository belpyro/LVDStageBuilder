using System;
using System.Collections.Generic;
using System.Linq;

namespace LVDStageBuilder
{
    public enum ResourceTreatment { Automatic, Propellant, Retained }

    public sealed class StageDefinition
    {
        public int Number;
        public string Name;
        public readonly Dictionary<string, ResourceTreatment> ResourceRules =
            new Dictionary<string, ResourceTreatment>(StringComparer.Ordinal);
    }

    public sealed class StageCatalog
    {
        public string CatalogId = Guid.NewGuid().ToString("N");
        public int NextNumber = 1;
        public long Revision;
        public bool IncludeSymmetry = true;
        public readonly List<StageDefinition> Stages = new List<StageDefinition>();
        public StageDefinition Find(int number) => Stages.Find(stage => stage.Number == number);
        public StageDefinition Create(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A stage name is required.");
            if (NextNumber >= 1000000) throw new InvalidOperationException("The stage number limit has been reached.");
            var stage = new StageDefinition { Number = NextNumber++, Name = name.Trim() };
            Stages.Add(stage);
            Revision++;
            return stage;
        }
        public bool CanAssign(int number) => number == 0 || Find(number) != null;
        public void Validate()
        {
            var numbers = new HashSet<int>();
            foreach (var stage in Stages)
                if (stage.Number <= 0 || !numbers.Add(stage.Number) || string.IsNullOrWhiteSpace(stage.Name))
                    throw new InvalidOperationException("The saved stage catalog contains invalid or duplicate stages.");
            NextNumber = Math.Max(Math.Max(1, NextNumber), Stages.Select(s => s.Number + 1).DefaultIfEmpty(1).Max());
        }
    }

    public sealed class ResourceData
    {
        public string Name;
        public double Amount, Capacity, DensityTonnes;
        public bool FlowEnabled = true;
        public double MassKg => Amount * DensityTonnes * 1000;
        public double CapacityKg => Capacity * DensityTonnes * 1000;
    }

    public sealed class PropellantData
    {
        public string Name;
        public double Ratio, DensityTonnes;
        public bool IgnoreForIsp;
    }

    public sealed class EnginePoint
    {
        public double PressureKPa, NominalIsp, ThrustKN, FlowKgS, LvdIsp;
    }

    public sealed class EngineData
    {
        public string PartKey, Configuration, EngineId;
        public double MinimumThrottle, MaximumThrottle = 1, ThrustLimiter = 1;
        public bool Supported = true;
        public bool Ready => Supported && Points.Count > 0;
        public string Warning;
        public readonly List<PropellantData> Propellants = new List<PropellantData>();
        public readonly List<EnginePoint> Points = new List<EnginePoint>();

        public void AddPoint(double pressure, double isp, double baseFlowKgS)
        {
            var normal = Propellants.Where(p => !p.IgnoreForIsp).Sum(p => p.Ratio * p.DensityTonnes);
            var total = Propellants.Sum(p => p.Ratio * p.DensityTonnes);
            if (!Finite(isp) || isp <= 0 || !Finite(baseFlowKgS) || baseFlowKgS <= 0 ||
                normal <= 0 || total <= 0 || Propellants.Any(p => p.Ratio < 0 || p.DensityTonnes < 0))
            {
                Supported = false;
                Warning = "Incomplete engine mass-flow or propellant data.";
                return;
            }
            var flow = baseFlowKgS * total / normal;
            var thrust = baseFlowKgS * 9.80665 * isp / 1000;
            Points.Add(new EnginePoint { PressureKPa = pressure, NominalIsp = isp,
                ThrustKN = thrust, FlowKgS = flow, LvdIsp = thrust * 1000 / (9.80665 * flow) });
        }
        public static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    public sealed class PartData
    {
        public string Key, Title, InternalName;
        public int StageNumber;
        public double? DryKg;
        public readonly List<string> Symmetry = new List<string>();
        public readonly List<ResourceData> Resources = new List<ResourceData>();
        public readonly List<EngineData> Engines = new List<EngineData>();
    }

    public sealed class ResourceTotal
    {
        public string Name;
        public double Amount, Capacity, MassKg, CapacityKg, EnabledMassKg;
        public bool IsPropellant;
        public ResourceTreatment Treatment;
        public double DensityKgPerUnit;
    }

    public sealed class StageReport
    {
        public StageDefinition Stage;
        public int PartCount;
        public double? StructuralKg, LvdDryKg, WetKg;
        public double PropellantKg, RetainedKg;
        public readonly List<ResourceTotal> Resources = new List<ResourceTotal>();
        public readonly List<EngineData> Engines = new List<EngineData>();
        public readonly List<string> Warnings = new List<string>();
    }

    public static class Calculator
    {
        public static IReadOnlyList<string> Assign(StageCatalog catalog, IList<PartData> parts,
            string selectedKey, int number)
        {
            if (!catalog.CanAssign(number)) throw new ArgumentException("The requested stage does not exist.");
            var selected = parts.First(p => p.Key == selectedKey);
            var keys = new HashSet<string> { selected.Key };
            if (catalog.IncludeSymmetry)
            {
                var queue = new Queue<string>(keys);
                while (queue.Count > 0)
                {
                    var key = queue.Dequeue();
                    var part = parts.FirstOrDefault(p => p.Key == key);
                    if (part == null) continue;
                    foreach (var other in part.Symmetry)
                        if (parts.Any(p => p.Key == other) && keys.Add(other)) queue.Enqueue(other);
                }
            }
            foreach (var part in parts.Where(p => keys.Contains(p.Key))) part.StageNumber = number;
            return keys.ToArray();
        }

        public static StageReport Calculate(StageDefinition stage, IEnumerable<PartData> source)
        {
            var parts = source.Where(p => p.StageNumber == stage.Number).ToArray();
            var result = new StageReport { Stage = stage, PartCount = parts.Length };
            if (parts.All(p => p.DryKg.HasValue && EngineData.Finite(p.DryKg.Value) && p.DryKg.Value >= 0))
                result.StructuralKg = parts.Sum(p => p.DryKg.Value);
            else result.Warnings.Add("UnknownPartMass");
            result.Engines.AddRange(parts.SelectMany(p => p.Engines));
            var engineFuels = new HashSet<string>(result.Engines.SelectMany(e => e.Propellants)
                .Where(p => p.Ratio > 0).Select(p => p.Name), StringComparer.Ordinal);
            foreach (var group in parts.SelectMany(p => p.Resources).GroupBy(r => r.Name))
            {
                ResourceTreatment rule;
                if (!stage.ResourceRules.TryGetValue(group.Key, out rule)) rule = ResourceTreatment.Automatic;
                var propellant = rule == ResourceTreatment.Propellant ||
                    (rule == ResourceTreatment.Automatic && engineFuels.Contains(group.Key));
                var resource = new ResourceTotal { Name = group.Key, Treatment = rule,
                    IsPropellant = propellant, Amount = group.Sum(r => r.Amount), Capacity = group.Sum(r => r.Capacity),
                    MassKg = group.Sum(r => r.MassKg), CapacityKg = group.Sum(r => r.CapacityKg),
                    DensityKgPerUnit = group.First().DensityTonnes * 1000,
                    EnabledMassKg = group.Where(r => r.FlowEnabled).Sum(r => r.MassKg) };
                result.Resources.Add(resource);
            }
            result.PropellantKg = result.Resources.Where(r => r.IsPropellant).Sum(r => r.MassKg);
            result.RetainedKg = result.Resources.Where(r => !r.IsPropellant).Sum(r => r.MassKg);
            result.LvdDryKg = result.StructuralKg + result.RetainedKg;
            result.WetKg = result.LvdDryKg + result.PropellantKg;
            if (result.Resources.Any(r => r.IsPropellant && r.MassKg > r.EnabledMassKg + 1e-8))
                result.Warnings.Add("DisabledResource");
            if (result.Engines.Any(e => !e.Ready)) result.Warnings.Add("UnsupportedEngine");
            if (engineFuels.Any(f => !result.Resources.Any(r => r.Name == f && r.Amount > 0)))
                result.Warnings.Add("ExternalFeed");
            if (parts.Length == 0) result.Warnings.Add("EmptyStage");
            return result;
        }
    }
}
