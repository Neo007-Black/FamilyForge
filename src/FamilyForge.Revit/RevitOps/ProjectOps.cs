using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace FamilyForge.Revit.RevitOps
{
    public static class ProjectOps
    {
        /// <summary>Load a saved .rfa into the active project (one undo step) and start placement when possible.</summary>
        public static string LoadAndPlace(UIApplication uiapp, string rfaPath)
        {
            var uidoc = uiapp.ActiveUIDocument ?? throw new InvalidOperationException("Open a project first.");
            var doc = uidoc.Document;
            if (doc.IsFamilyDocument)
            {
                // The user built into an open family: load it into the first open project instead (no placement from here).
                var project = uiapp.Application.Documents.Cast<Document>().FirstOrDefault(d => !d.IsFamilyDocument && !d.IsLinked);
                if (project == null) return $"Saved {System.IO.Path.GetFileName(rfaPath)}. Open a project to load it.";
                using (var t = new Transaction(project, "FamilyForge: load family"))
                {
                    t.Start();
                    project.LoadFamily(rfaPath, new OverwriteLoadOptions(), out Family loaded);
                    t.Commit();
                }
                return $"Saved and loaded into '{project.Title}'. Switch to that project to place it.";
            }
            // A hidden family document with the same name makes Revit's Edit Family silently do nothing.
            CloseHiddenFamilyDocuments(uiapp, System.IO.Path.GetFileNameWithoutExtension(rfaPath));
            if (doc.IsFamilyDocument) throw new InvalidOperationException("The active document is a family. Switch to a project to load the family.");

            Family family;
            FamilySymbol symbol = null;
            using (var t = new Transaction(doc, "FamilyForge: load family"))
            {
                t.Start();
                if (!doc.LoadFamily(rfaPath, new OverwriteLoadOptions(), out family))
                {
                    // Already loaded and unchanged: find it by name.
                    string name = System.IO.Path.GetFileNameWithoutExtension(rfaPath);
                    family = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().FirstOrDefault(f => f.Name == name);
                }
                if (family == null) { t.RollBack(); throw new InvalidOperationException("Revit could not load the family."); }
                symbol = family.GetFamilySymbolIds().Select(id => doc.GetElement(id)).OfType<FamilySymbol>().FirstOrDefault();
                if (symbol != null && !symbol.IsActive) symbol.Activate();
                t.Commit();
            }

            var view = uidoc.ActiveView;
            bool placeable = view != null && (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.ThreeD || view.ViewType == ViewType.CeilingPlan
                                              || view.ViewType == ViewType.Elevation || view.ViewType == ViewType.Section);
            if (symbol != null && placeable)
            {
                uidoc.PostRequestForElementTypePlacement(symbol);
                return $"Loaded '{family.Name}'. Click in the view to place it.";
            }
            return $"Loaded '{family.Name}'. Place it from Project Browser → Families.";
        }

        /// <summary>Open a saved family in the Family Editor (the normal Revit way, with views).</summary>
        public static void OpenInFamilyEditor(UIApplication uiapp, string rfaPath)
        {
            CloseHiddenFamilyDocuments(uiapp, System.IO.Path.GetFileNameWithoutExtension(rfaPath));
            uiapp.OpenAndActivateDocument(rfaPath);
        }

        /// <summary>
        /// Closes family documents that are open without any window: FamilyForge temp builds, and any
        /// background copy whose title matches <paramref name="title"/>. Documents the user has open in a window are never touched.
        /// </summary>
        public static int CloseHiddenFamilyDocuments(UIApplication uiapp, string title = null)
        {
            string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FamilyForge");
            int closed = 0;
            foreach (var d in uiapp.Application.Documents.Cast<Document>().ToList())
            {
                if (!d.IsFamilyDocument || d.IsLinked) continue;
                bool hasWindow;
                try { hasWindow = new UIDocument(d).GetOpenUIViews().Count > 0; } catch { hasWindow = true; }
                if (hasWindow) continue;
                string docTitle = System.IO.Path.GetFileNameWithoutExtension(d.Title ?? "");
                bool ours = !string.IsNullOrEmpty(d.PathName) && d.PathName.StartsWith(temp, StringComparison.OrdinalIgnoreCase);
                bool sameName = title != null && string.Equals(docTitle, title, StringComparison.OrdinalIgnoreCase);
                if (!ours && !sameName) continue;
                try { if (d.Close(false)) closed++; } catch { /* leave it; Revit will clear it on restart */ }
            }
            return closed;
        }
    }
}
