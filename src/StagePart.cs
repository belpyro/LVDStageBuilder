using System;
using UnityEngine;

namespace LVDStageBuilder
{
    public sealed class LVDStagePart : PartModule
    {
        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = true,
            guiName = "#LVDStageBuilder_StageNumber"),
         UI_FloatEdit(scene = UI_Scene.Editor, minValue = 0, maxValue = 100,
            incrementSlide = 1, incrementSmall = 1, incrementLarge = 10, sigFigs = 0)]
        public float stageNumber;

        [KSPField(guiActive = false, guiActiveEditor = true, guiName = "#LVDStageBuilder_StageName")]
        public string stageName = "";
        internal StageCatalog SavedCatalog;
        private int lastNumber;
        private bool binding;
        public int Number => Mathf.RoundToInt(stageNumber);

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            try
            {
                var loaded = Persistence.LoadPart(node);
                SavedCatalog = loaded.Catalog;
                stageNumber = loaded.Number;
            }
            catch (Exception error) { Debug.LogWarning("[LVDStageBuilder] Invalid saved catalog: " + error.Message); }
            lastNumber = Number;
        }
        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            Persistence.SavePart(node, Number, SavedCatalog);
        }
        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            if (!HighLogic.LoadedSceneIsEditor) return;
            var control = Fields[nameof(stageNumber)].uiControlEditor as UI_FloatEdit;
            if (control != null)
            {
                // Explicit propagation below is the only symmetry write path.
                control.affectSymCounterparts = UI_Scene.None;
                control.onFieldChanged = OnNumberChanged;
            }
            Refresh();
        }
        private void OnNumberChanged(BaseField field, object previous)
        {
            if (binding || EditorWindow.Instance == null) return;
            var original = lastNumber;
            var requested = Number;
            if (!EditorWindow.Instance.Assign(part, requested))
                SetNumber(original);
        }
        internal void SetNumber(int value)
        {
            binding = true;
            stageNumber = value;
            lastNumber = value;
            binding = false;
            Refresh();
        }
        internal void Refresh()
        {
            var catalog = EditorWindow.Instance?.Catalog ?? SavedCatalog;
            var stage = catalog?.Find(Number);
            stageName = Number == 0 ? Text.Get("Unassigned") : stage?.Name ?? Text.Get("UnknownStage");
            var field = Fields[nameof(stageNumber)];
            field.guiName = Text.Get("StageNumber");
            Fields[nameof(stageName)].guiName = Text.Get("StageName");
            var control = field.uiControlEditor as UI_FloatEdit;
            if (control != null) control.maxValue = Math.Max(100, catalog?.NextNumber ?? 1);
        }
    }
}
