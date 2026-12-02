using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;

namespace LVDStageBuilder
{
    public static class Persistence
    {
        public const string NodeName = "LVD_STAGE_CATALOG";
        public sealed class PartState
        {
            public int Number;
            public StageCatalog Catalog;
        }
        public static PartState LoadPart(ConfigNode module)
        {
            double number;
            var state = new PartState();
            if (double.TryParse(module.GetValue("stageNumber"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out number) && EngineData.Finite(number) &&
                number >= 0 && number < 1000000 && Math.Abs(number - Math.Round(number)) < .0001)
                state.Number = (int)Math.Round(number);
            if (module.HasNode(NodeName)) state.Catalog = Load(module.GetNode(NodeName));
            return state;
        }
        public static void SavePart(ConfigNode module, int number, StageCatalog catalog)
        {
            if (number < 0 || number >= 1000000) throw new ArgumentOutOfRangeException(nameof(number));
            module.RemoveValues("stageNumber");
            module.AddValue("stageNumber", number.ToString(CultureInfo.InvariantCulture));
            module.RemoveNodes(NodeName);
            if (catalog != null) module.AddNode(Save(catalog));
        }
        public static StageCatalog RestoreCatalog(StageCatalog root, IEnumerable<StageCatalog> copies)
        {
            // Prefer the craft root over a recently imported subassembly's catalog.
            if (root != null && (root.Stages.Count > 0 || root.NextNumber > 1 || root.Revision > 0))
                return root;
            var candidates = copies.Where(c => c != null &&
                (c.Stages.Count > 0 || c.NextNumber > 1 || c.Revision > 0)).ToArray();
            if (candidates.Length == 0) return root ?? new StageCatalog();
            return candidates.GroupBy(c => c.CatalogId).OrderByDescending(g => g.Count())
                .First().OrderByDescending(c => c.Revision).First();
        }
        public static ConfigNode Save(StageCatalog catalog)
        {
            var node = new ConfigNode(NodeName);
            node.AddValue("version", 1);
            node.AddValue("catalogId", catalog.CatalogId);
            node.AddValue("nextNumber", catalog.NextNumber);
            node.AddValue("revision", catalog.Revision);
            node.AddValue("includeSymmetry", catalog.IncludeSymmetry);
            foreach (var stage in catalog.Stages)
            {
                var item = node.AddNode("STAGE");
                item.AddValue("number", stage.Number);
                item.AddValue("name", stage.Name);
                foreach (var rule in stage.ResourceRules)
                {
                    var value = item.AddNode("RESOURCE_RULE");
                    value.AddValue("resource", rule.Key);
                    value.AddValue("treatment", rule.Value.ToString());
                }
            }
            return node;
        }
        public static StageCatalog Load(ConfigNode node)
        {
            var catalog = new StageCatalog();
            if (node == null) return catalog;
            int version;
            if (!int.TryParse(node.GetValue("version"), out version) || version != 1)
                throw new InvalidOperationException("Unsupported stage catalog version.");
            if (node.HasValue("catalogId")) catalog.CatalogId = node.GetValue("catalogId");
            int next; long revision; bool symmetry;
            if (int.TryParse(node.GetValue("nextNumber"), out next)) catalog.NextNumber = next;
            if (long.TryParse(node.GetValue("revision"), NumberStyles.Integer, CultureInfo.InvariantCulture, out revision))
                catalog.Revision = revision;
            if (bool.TryParse(node.GetValue("includeSymmetry"), out symmetry)) catalog.IncludeSymmetry = symmetry;
            foreach (var item in node.GetNodes("STAGE"))
            {
                int number;
                if (!int.TryParse(item.GetValue("number"), out number)) throw new InvalidOperationException("Invalid stage number.");
                var stage = new StageDefinition { Number = number, Name = item.GetValue("name") };
                foreach (var value in item.GetNodes("RESOURCE_RULE"))
                {
                    ResourceTreatment treatment;
                    if (value.HasValue("resource") && Enum.TryParse(value.GetValue("treatment"), out treatment) &&
                        Enum.IsDefined(typeof(ResourceTreatment), treatment))
                        stage.ResourceRules[value.GetValue("resource")] = treatment;
                }
                catalog.Stages.Add(stage);
            }
            catalog.Validate();
            return catalog;
        }
    }
}
