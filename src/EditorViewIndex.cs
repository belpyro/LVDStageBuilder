using System.Collections.Generic;

namespace LVDStageBuilder
{
    public sealed class Membership
    {
        public int Number;
        public string Title;
    }

    public sealed class StageView
    {
        public int Number, PartCount;
        public string Header;
        public readonly List<string> PartRows = new List<string>();
    }

    public sealed class EditorViewIndex
    {
        public readonly List<StageView> Stages = new List<StageView>();
        private readonly Dictionary<int, StageView> byNumber = new Dictionary<int, StageView>();
        public int AssignedCount { get; private set; }
        public int PartCount { get; private set; }
        public int RebuildCount { get; private set; }
        public StageView Find(int number)
        {
            StageView view;
            return byNumber.TryGetValue(number, out view) ? view : null;
        }
        public void Rebuild(StageCatalog catalog, IEnumerable<Membership> parts)
        {
            RebuildCount++;
            Stages.Clear(); byNumber.Clear();
            AssignedCount = 0; PartCount = 0;
            var groups = new Dictionary<int, Dictionary<string, int>>();
            foreach (var stage in catalog.Stages)
            {
                var view = new StageView { Number = stage.Number };
                Stages.Add(view); byNumber.Add(stage.Number, view);
                groups.Add(stage.Number, new Dictionary<string, int>());
            }
            foreach (var part in parts)
            {
                PartCount++;
                var view = Find(part.Number);
                if (view == null) continue;
                view.PartCount++; AssignedCount++;
                var title = part.Title ?? "";
                int count;
                groups[part.Number].TryGetValue(title, out count);
                groups[part.Number][title] = count + 1;
            }
            foreach (var stage in catalog.Stages)
            {
                var view = byNumber[stage.Number];
                view.Header = "#" + stage.Number + " " + stage.Name + " (" + view.PartCount + ")";
                foreach (var group in groups[stage.Number])
                    view.PartRows.Add(group.Key + " × " + group.Value);
            }
        }
    }
}
