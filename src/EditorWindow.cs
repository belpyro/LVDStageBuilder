using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KSP.UI.Screens;
using UnityEngine;

namespace LVDStageBuilder
{
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public sealed class EditorWindow : MonoBehaviour
    {
        internal static EditorWindow Instance;
        internal StageCatalog Catalog = new StageCatalog();
        private const string LockName = "LVDStageBuilderWindow";
        private ApplicationLauncherButton launcher;
        private Texture2D icon;
        private Rect window = new Rect(50, 80, 1000, 690);
        private Vector2 stageScroll, contentScroll;
        private GUIStyle wrapped, wrappedButton;
        private bool resizing;
        private int resizeControl;
        private Vector2 resizeMouseStart;
        private WindowBox resizeWindowStart;
        private WindowBox? requestedWindow;
        private List<Part> parts = new List<Part>();
        private HashSet<int> knownParts = new HashSet<int>();
        private readonly HashSet<Part> partSet = new HashSet<Part>();
        private readonly Dictionary<Part, LVDStagePart> modules = new Dictionary<Part, LVDStagePart>();
        private readonly EditorViewIndex viewIndex = new EditorViewIndex();
        private bool reconcilePending, restorePending, viewDirty = true;
        private Export.EngineGroup[] reportEngines = new Export.EngineGroup[0];
        private bool visible, hidden, locked, publishing;
        private int selected;
        private string newName = "", notice = "";
        private StageReport report;
        private Action deferred;
        private float nextRefresh;

        private void Awake()
        {
            Instance = this;
            GameEvents.onGUIApplicationLauncherReady.Add(CreateButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            GameEvents.onEditorShipModified.Add(ShipModified);
            GameEvents.onEditorLoad.Add(CraftLoaded);
            GameEvents.onEditorUndo.Add(RestoreRequested);
            GameEvents.onEditorRedo.Add(RestoreRequested);
            GameEvents.onHideUI.Add(Hide);
            GameEvents.onShowUI.Add(Show);
        }
        private void Start() { CreateButton(); Reconcile(); }
        private void Hide() { hidden = true; CancelResize(); Unlock(); }
        private void Show() { hidden = false; }
        private void OnApplicationFocus(bool focused) { if (!focused) { CancelResize(); Unlock(); } }
        private void CreateButton()
        {
            if (launcher != null || ApplicationLauncher.Instance == null || !ApplicationLauncher.Ready) return;
            icon = new Texture2D(ToolbarLabel.Size, ToolbarLabel.Size, TextureFormat.ARGB32, false);
            var mask = ToolbarLabel.Mask();
            var pixels = new Color32[mask.Length];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(224, 235, 215, mask[i]);
            icon.SetPixels32(pixels); icon.Apply(false, true);
            launcher = ApplicationLauncher.Instance.AddModApplication(() => visible = true,
                () => { visible = false; CancelResize(); Unlock(); }, null, null, null, null,
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH, icon);
        }
        private void RemoveButton()
        {
            if (launcher != null && ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveModApplication(launcher);
            launcher = null;
            if (icon != null) Destroy(icon);
            icon = null;
        }
        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(CreateButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(RemoveButton);
            GameEvents.onEditorShipModified.Remove(ShipModified);
            GameEvents.onEditorLoad.Remove(CraftLoaded);
            GameEvents.onEditorUndo.Remove(RestoreRequested);
            GameEvents.onEditorRedo.Remove(RestoreRequested);
            GameEvents.onHideUI.Remove(Hide);
            GameEvents.onShowUI.Remove(Show);
            CancelResize(); Unlock(); RemoveButton();
            if (Instance == this) Instance = null;
        }
        private void Unlock() { if (locked) InputLockManager.RemoveControlLock(LockName); locked = false; }
        private void Update()
        {
            if (reconcilePending)
            {
                if (restorePending || MembershipChanged()) Reconcile();
                else reconcilePending = false;
            }
            if (Time.realtimeSinceStartup >= nextRefresh)
            {
                nextRefresh = Time.realtimeSinceStartup + 1f;
                if (MembershipChanged()) Reconcile();
            }
            if (!visible || hidden) { Unlock(); return; }
            var mouse = Input.mousePosition;
            var inside = resizing || window.Contains(new Vector2(mouse.x, Screen.height - mouse.y));
            if (inside && !locked) { InputLockManager.SetControlLock(ControlTypes.EDITOR_LOCK, LockName); locked = true; }
            else if (!inside) Unlock();
        }
        private void ShipModified(ShipConstruct ship)
        {
            if (publishing) return;
            reconcilePending = true;
            report = null;
            notice = Text.Get("Changed");
        }
        private bool MembershipChanged()
        {
            var current = EditorLogic.fetch?.ship?.parts;
            if (current == null) return parts.Count > 0;
            if (current.Count != knownParts.Count) return true;
            for (int i = 0; i < current.Count; i++)
                if (current[i] == null || !knownParts.Contains(current[i].GetInstanceID())) return true;
            return false;
        }
        private void CraftLoaded(ShipConstruct ship, CraftBrowserDialog.LoadType loadType)
        {
            reconcilePending = true;
            if (loadType == CraftBrowserDialog.LoadType.Normal) restorePending = true;
            report = null;
        }
        private void RestoreRequested(ShipConstruct ship)
        {
            reconcilePending = true; restorePending = true; report = null;
        }
        private void Reconcile()
        {
            var current = EditorLogic.fetch?.ship?.parts;
            if (current == null) return;
            var incoming = current.Where(p => p != null).ToList();
            var ids = new HashSet<int>(incoming.Select(p => p.GetInstanceID()));
            var incomingModules = incoming.Select(p => p.FindModuleImplementing<LVDStagePart>()).Where(m => m != null).ToArray();
            var restoring = restorePending || !ids.Overlaps(knownParts);
            if (restoring)
            {
                var root = incoming.FirstOrDefault(p => p.parent == null)?.FindModuleImplementing<LVDStagePart>();
                Catalog = Persistence.RestoreCatalog(root?.SavedCatalog, incomingModules.Select(m => m.SavedCatalog));
                selected = Catalog.Stages.FirstOrDefault()?.Number ?? 0;
                report = null;
            }
            parts = incoming;
            modules.Clear(); partSet.Clear();
            foreach (var part in parts) partSet.Add(part);
            foreach (var module in incomingModules)
            {
                var foreign = (restoring || !knownParts.Contains(module.part.GetInstanceID())) &&
                    module.SavedCatalog != null && module.SavedCatalog.CatalogId != Catalog.CatalogId;
                if (foreign || !Catalog.CanAssign(module.Number)) module.SetNumber(0);
                module.SavedCatalog = Catalog;
                modules[module.part] = module;
                module.Refresh();
            }
            knownParts = ids;
            reconcilePending = false; restorePending = false; viewDirty = true;
        }
        private void Publish(bool catalogChanged = true)
        {
            if (catalogChanged)
            {
                Catalog.Revision++;
                foreach (var module in modules.Values)
                {
                    module.SavedCatalog = Catalog;
                    module.Refresh();
                }
            }
            report = null;
            viewDirty = true;
            publishing = true;
            try { if (EditorLogic.fetch?.ship != null) GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship); }
            finally { publishing = false; }
        }
        internal bool Assign(Part part, int number)
        {
            if (restorePending || !partSet.Contains(part) || (reconcilePending && MembershipChanged())) Reconcile();
            else reconcilePending = false;
            if (!Catalog.CanAssign(number) || !partSet.Contains(part))
            {
                notice = Text.Get("InvalidStage", number.ToString());
                ScreenMessages.PostScreenMessage(notice, 3f, ScreenMessageStyle.UPPER_CENTER);
                return false;
            }
            // Traverse actual symmetry references only, never the part tree.
            var targets = new HashSet<Part> { part };
            if (Catalog.IncludeSymmetry)
            {
                var queue = new Queue<Part>(targets);
                while (queue.Count > 0)
                    foreach (var other in queue.Dequeue().symmetryCounterparts)
                        if (other != null && partSet.Contains(other) && targets.Add(other)) queue.Enqueue(other);
            }
            foreach (var target in targets)
            {
                LVDStagePart module;
                if (modules.TryGetValue(target, out module)) module.SetNumber(number);
            }
            notice = Text.Get("Assigned", number.ToString(), targets.Count.ToString());
            Publish(false);
            return true;
        }
        private void RefreshView()
        {
            if (!viewDirty) return;
            var membership = new List<Membership>(parts.Count);
            foreach (var part in parts)
            {
                LVDStagePart module;
                membership.Add(new Membership { Number = modules.TryGetValue(part, out module) ? module.Number : 0,
                    Title = part.partInfo?.title ?? part.name });
            }
            viewIndex.Rebuild(Catalog, membership);
            viewDirty = false;
        }
        private void OnGUI()
        {
            if (!visible || hidden || !HighLogic.LoadedSceneIsEditor) return;
            RefreshView();
            var originalSkin = GUI.skin;
            GUI.skin = HighLogic.Skin;
            if (wrapped == null)
            {
                wrapped = new GUIStyle(GUI.skin.label) { wordWrap = true, stretchWidth = true };
                wrappedButton = new GUIStyle(GUI.skin.button) { wordWrap = true, stretchWidth = true };
            }
            window = RectOf(WindowGeometry.Fit(BoxOf(window), Screen.width, Screen.height));
            // Explicit window and panel bounds prevent GUILayout minimum heights
            // from expanding the window below the bottom of the screen.
            requestedWindow = null;
            try
            {
                var actual = GUI.Window(GetInstanceID(), window, DrawWindow, Text.Get("Title"));
                // GUI.Window returns the size passed before its callback. Apply
                // a resize requested by that callback after the native return.
                window = requestedWindow.HasValue ? RectOf(requestedWindow.Value) : actual;
            }
            finally { GUI.skin = originalSkin; }
            if (deferred != null)
            {
                var action = deferred; deferred = null;
                try { action(); }
                catch (Exception error) { Debug.LogError("[LVDStageBuilder] Editor operation failed: " + error); notice = Text.Get("OperationFailed"); }
            }
        }
        private void DrawWindow(int id)
        {
            var footerHeight = wrapped.CalcHeight(new GUIContent(notice), Math.Max(1, window.width - 24));
            var areas = WindowGeometry.Areas(window.width, window.height, footerHeight);
            GUILayout.BeginArea(RectOf(areas.Header));
            GUILayout.BeginHorizontal();
            var symmetry = GUILayout.Toggle(Catalog.IncludeSymmetry, Text.Get("IncludeSymmetry"));
            if (symmetry != Catalog.IncludeSymmetry) deferred = () => { Catalog.IncludeSymmetry = symmetry; Publish(); };
            GUILayout.FlexibleSpace();
            GUILayout.Label(Text.Get("Coverage", viewIndex.AssignedCount.ToString(), viewIndex.PartCount.ToString()));
            if (GUILayout.Button(Text.Get("Close"), GUILayout.Width(75))) { visible = false; CancelResize(); launcher?.SetFalse(false); Unlock(); }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            GUILayout.BeginArea(RectOf(areas.Stages));
            GUILayout.Label(Text.Get("Stages"));
            newName = GUILayout.TextField(newName, 80);
            GUI.enabled = parts.Count > 0 && !string.IsNullOrWhiteSpace(newName);
            if (GUILayout.Button(Text.Get("Create")))
                deferred = () => { var stage = Catalog.Create(newName); selected = stage.Number; newName = ""; Publish(); };
            GUI.enabled = true;
            GUILayout.Label(Text.Get("NextNumber", Catalog.NextNumber.ToString()));
            stageScroll = GUILayout.BeginScrollView(stageScroll, false, true,
                GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true), GUILayout.MinHeight(0));
            foreach (var stageView in viewIndex.Stages)
            {
                if (GUILayout.Toggle(selected == stageView.Number, stageView.Header, wrappedButton, GUILayout.MinWidth(0)))
                {
                    if (selected != stageView.Number) { selected = stageView.Number; report = null; }
                }
            }
            GUILayout.EndScrollView();
            var chosen = Catalog.Find(selected);
            GUI.enabled = chosen != null;
            if (GUILayout.Button(Text.Get("Rename"), wrappedButton, GUILayout.MinWidth(0))) deferred = () => {
                if (string.IsNullOrWhiteSpace(newName)) return;
                chosen.Name = newName.Trim(); newName = ""; Publish();
            };
            if (GUILayout.Button(Text.Get("Delete"), wrappedButton, GUILayout.MinWidth(0))) deferred = () => {
                foreach (var module in modules.Values)
                {
                    if (module.Number == chosen.Number) module.SetNumber(0);
                }
                Catalog.Stages.Remove(chosen); selected = Catalog.Stages.FirstOrDefault()?.Number ?? 0; Publish();
            };
            GUI.enabled = true;
            GUILayout.EndArea();
            GUILayout.BeginArea(RectOf(areas.Content));
            contentScroll = GUILayout.BeginScrollView(contentScroll, false, true,
                GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true), GUILayout.MinHeight(0));
            if (chosen == null) GUILayout.Label(Text.Get("Workflow"), wrapped, GUILayout.MinWidth(0));
            else
            {
                GUILayout.Label("#" + chosen.Number + " " + chosen.Name, wrapped, GUILayout.MinWidth(0));
                var stageView = viewIndex.Find(selected);
                if (stageView != null)
                    foreach (var row in stageView.PartRows) GUILayout.Label(row, wrapped, GUILayout.MinWidth(0));
                GUILayout.Space(10);
                if (GUILayout.Button(Text.Get("Calculate"))) deferred = Calculate;
                if (report != null) DrawReport();
                else GUILayout.Label(Text.Get("CalculateHint"), wrapped, GUILayout.MinWidth(0));
            }
            GUILayout.Space(12);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            GUI.Label(RectOf(areas.Footer), notice, wrapped);
            DrawResizeGrip(RectOf(areas.ResizeGrip));
            if (!resizing) GUI.DragWindow(RectOf(areas.TitleDrag));
        }
        private static WindowBox BoxOf(Rect value) => new WindowBox(value.x, value.y, value.width, value.height);
        private static Rect RectOf(WindowBox value) => new Rect(value.X, value.Y, value.Width, value.Height);
        private void CancelResize()
        {
            if (resizing && GUIUtility.hotControl == resizeControl) GUIUtility.hotControl = 0;
            resizing = false;
        }
        private void DrawResizeGrip(Rect handle)
        {
            var control = GUIUtility.GetControlID("LVDStageBuilderResize".GetHashCode(), FocusType.Passive, handle);
            var e = Event.current;
            var kind = e.GetTypeForControl(control);
            if (kind == EventType.MouseDown && e.button == 0 && handle.Contains(e.mousePosition))
            {
                resizeControl = control; resizing = true; GUIUtility.hotControl = control;
                resizeMouseStart = GUIUtility.GUIToScreenPoint(e.mousePosition);
                resizeWindowStart = BoxOf(window); e.Use();
            }
            else if (resizing && GUIUtility.hotControl == control && kind == EventType.MouseDrag)
            {
                var delta = GUIUtility.GUIToScreenPoint(e.mousePosition) - resizeMouseStart;
                requestedWindow = WindowGeometry.Resize(resizeWindowStart, delta.x, delta.y, Screen.width, Screen.height);
                e.Use();
            }
            else if (resizing && kind == EventType.MouseUp)
            {
                CancelResize(); e.Use();
            }
            else if (resizing && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                requestedWindow = resizeWindowStart; CancelResize(); e.Use();
            }
            if (e.type == EventType.Repaint)
            {
                var old = GUI.color;
                GUI.color = GUI.skin.label.normal.textColor;
                for (int diagonal = 0; diagonal < 3; diagonal++)
                    for (int step = 0; step < 3 + diagonal * 3; step++)
                        GUI.DrawTexture(new Rect(handle.xMax - 5 - step, handle.yMax - 6 - diagonal * 4 + step, 1, 1), Texture2D.whiteTexture);
                GUI.color = old;
            }
            GUI.Label(handle, new GUIContent("", Text.Get("Resize")));
        }
        private void Calculate()
        {
            var stage = Catalog.Find(selected);
            if (stage == null) return;
            report = Calculator.Calculate(stage, CraftReader.Read(parts));
            reportEngines = Export.Groups(report).ToArray();
            notice = Text.Get("Calculated");
        }
        private void Metric(string key, double? tonnes) => GUILayout.Label(Text.Get(key) + ": " + Text.Number(tonnes) + " " + Text.Get("Tonnes"), wrapped, GUILayout.MinWidth(0));
        private void DrawReport()
        {
            Metric("StructuralMass", report.StructuralKg / 1000);
            Metric("RetainedMass", report.RetainedKg / 1000);
            Metric("LvdDryMass", report.LvdDryKg / 1000);
            Metric("PropellantMass", report.PropellantKg / 1000);
            Metric("WetMass", report.WetKg / 1000);
            GUILayout.Space(8);
            GUILayout.Label(Text.Get("Resources"));
            foreach (var resource in report.Resources)
            {
                GUILayout.Label(resource.Name + ": " + Text.Number(resource.MassKg / 1000) + " " + Text.Get("Tonnes") +
                    " / " + Text.Get("Capacity") + " " + Text.Number(resource.CapacityKg / 1000) + " " + Text.Get("Tonnes"), wrapped, GUILayout.MinWidth(0));
                GUILayout.Label(Text.Get("Amount") + ": " + Text.Number(resource.Amount), wrapped, GUILayout.MinWidth(0));
                if (GUILayout.Button(Text.Get("Rule" + resource.Treatment), wrappedButton, GUILayout.MinWidth(0)))
                    deferred = () => { report.Stage.ResourceRules[resource.Name] =
                        (ResourceTreatment)(((int)resource.Treatment + 1) % 3); Publish(); Calculate(); };
                GUILayout.Space(5);
            }
            GUILayout.Space(8);
            GUILayout.Label(Text.Get("Engines"));
            foreach (var group in reportEngines)
            {
                var engine = group.Engine;
                GUILayout.Label(engine.Configuration + " × " + group.Count, wrapped, GUILayout.MinWidth(0));
                if (!engine.Ready) GUILayout.Label(Text.Get("WarningUnsupportedEngine"), wrapped, GUILayout.MinWidth(0));
                else foreach (var point in engine.Points)
                    GUILayout.Label(Text.Get("EnginePoint", Text.Number(point.PressureKPa, 3),
                        Text.Number(point.ThrustKN * group.Count), Text.Number(point.NominalIsp),
                        Text.Number(point.LvdIsp), Text.Number(point.FlowKgS * group.Count)), wrapped, GUILayout.MinWidth(0));
            }
            foreach (var warning in report.Warnings) GUILayout.Label(Text.Get("Warning" + warning), wrapped, GUILayout.MinWidth(0));
            GUILayout.Label(Text.Get("Scope"), wrapped, GUILayout.MinWidth(0));
            if (GUILayout.Button(Text.Get("Copy"), wrappedButton, GUILayout.MinWidth(0))) deferred = () => GUIUtility.systemCopyBuffer = Export.TextReport(report);
            if (GUILayout.Button(Text.Get("Export"), wrappedButton, GUILayout.MinWidth(0))) deferred = ExportReport;
        }
        private void ExportReport()
        {
            var folder = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/LVDStageBuilder/PluginData/Exports");
            Directory.CreateDirectory(folder);
            var shipName = EditorLogic.fetch?.ship?.shipName;
            // Read live part data once for the complete vessel export.
            var snapshot = CraftReader.Read(parts);
            var reports = Catalog.Stages.Select(stage => Calculator.Calculate(stage, snapshot)).ToArray();
            var prefix = Path.Combine(folder, Export.FileStem(shipName, DateTime.UtcNow));
            File.WriteAllText(prefix + ".txt", Export.VesselTextReport(shipName, reports), new UTF8Encoding(false));
            File.WriteAllText(prefix + ".csv", Export.VesselCsvReport(shipName, reports), new UTF8Encoding(false));
            File.WriteAllText(prefix + ".json", Export.VesselJsonReport(shipName, reports), new UTF8Encoding(false));
            notice = Text.Get("Exported", folder);
        }
    }
}
