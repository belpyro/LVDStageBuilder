using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace LVDStageBuilder
{
    internal static class CraftReader
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        internal static string Key(Part part) => part.GetInstanceID().ToString(CultureInfo.InvariantCulture);
        internal static List<PartData> Read(IEnumerable<Part> source)
        {
            return source.Where(p => p != null).Select(ReadPart).ToList();
        }
        private static PartData ReadPart(Part part)
        {
            var data = new PartData { Key = Key(part), Title = part.partInfo?.title ?? part.name,
                InternalName = part.partInfo?.name ?? part.name,
                StageNumber = part.FindModuleImplementing<LVDStagePart>()?.Number ?? 0 };
            try
            {
                // Part.mass is already modified. Recompute with the prefab baseline,
                // exactly as Part.UpdateMass does; never add modifiers to Part.mass.
                var prefab = part.partInfo?.partPrefab;
                var mass = prefab != null ? Math.Max(part.partInfo.MinimumMass,
                    prefab.mass + part.GetModuleMass(prefab.mass, ModifierStagingSituation.CURRENT)) : part.mass;
                if (EngineData.Finite(mass) && mass >= 0) data.DryKg = mass * 1000d;
            }
            catch (Exception error) { UnityEngine.Debug.LogWarning("[LVDStageBuilder] Unable to read part mass: " + error.Message); }
            foreach (var other in part.symmetryCounterparts.Where(p => p != null)) data.Symmetry.Add(Key(other));
            foreach (PartResource resource in part.Resources)
                data.Resources.Add(new ResourceData { Name = resource.resourceName, Amount = resource.amount,
                    Capacity = resource.maxAmount, DensityTonnes = resource.info.density, FlowEnabled = resource.flowState });
            foreach (var engine in part.FindModulesImplementing<ModuleEngines>())
            {
                if (!IsSelectedMode(part, engine)) continue;
                data.Engines.Add(ReadEngine(part, engine));
            }
            return data;
        }
        private static bool IsSelectedMode(Part part, ModuleEngines engine)
        {
            foreach (var mode in part.FindModulesImplementing<MultiModeEngine>())
            {
                var primary = Read(mode, "primaryEngineID") as string;
                var secondary = Read(mode, "secondaryEngineID") as string;
                if (engine.engineID != primary && engine.engineID != secondary) continue;
                var running = Read(mode, "runningPrimary") as bool?;
                if (!running.HasValue) return false;
                return engine.engineID == (running.Value ? primary : secondary);
            }
            return true;
        }
        private static EngineData ReadEngine(Part part, ModuleEngines engine)
        {
            var config = part.Modules.Cast<PartModule>().FirstOrDefault(m =>
                (m.moduleName == "ModuleEngineConfigs" || m.moduleName == "ModuleHybridEngine") &&
                (Read(m, "pModule") == null || ReferenceEquals(Read(m, "pModule"), engine)));
            var limiter = Math.Max(0, Math.Min(1, engine.thrustPercentage / 100d));
            var result = new EngineData { PartKey = Key(part), EngineId = engine.engineID,
                Configuration = Read(config, "configuration") as string ?? engine.engineID ?? part.partInfo.name,
                MinimumThrottle = engine.throttleLocked || engine.maxFuelFlow <= 0 ? 1 :
                    Math.Max(0, Math.Min(1, engine.minFuelFlow / engine.maxFuelFlow)), ThrustLimiter = limiter };
            foreach (var propellant in engine.propellants)
            {
                var definition = PartResourceLibrary.Instance.GetDefinition(propellant.name);
                if (definition == null) { result.Supported = false; result.Warning = "Unknown propellant density."; continue; }
                result.Propellants.Add(new PropellantData { Name = propellant.name, Ratio = propellant.ratio,
                    DensityTonnes = definition.density, IgnoreForIsp = propellant.ignoreForIsp });
            }
            if (engine.atmChangeFlow || engine.useAtmCurve || engine.useVelCurve || engine.useAtmCurveIsp ||
                engine.useVelCurveIsp || engine.useThrottleIspCurve || (Read(engine, "useThrustCurve") as bool? == true))
            {
                result.Supported = false;
                result.Warning = "Variable flow, velocity, temperature, throttle or remaining-fuel performance requires a richer LVD model.";
            }
            try
            {
                var vacuumIsp = engine.atmosphereCurve.Evaluate(0);
                var baseFlow = engine.maxFuelFlow > 0 ? engine.maxFuelFlow * 1000d * limiter :
                    engine.maxThrust * 1000d * limiter / (9.80665 * vacuumIsp);
                var pressures = new SortedSet<double> { 0, 1 };
                foreach (var key in engine.atmosphereCurve.Curve.keys)
                    if (key.time >= 0) pressures.Add(key.time);
                foreach (var atmosphere in pressures)
                    result.AddPoint(atmosphere * 101.325, engine.atmosphereCurve.Evaluate((float)atmosphere), baseFlow);
            }
            catch (Exception error) { result.Supported = false; result.Warning = "Engine curve unavailable: " + error.Message; }
            return result;
        }
        private static object Read(object target, string name)
        {
            if (target == null) return null;
            var type = target.GetType();
            return type.GetField(name, Members)?.GetValue(target) ?? type.GetProperty(name, Members)?.GetValue(target, null);
        }
    }
}
