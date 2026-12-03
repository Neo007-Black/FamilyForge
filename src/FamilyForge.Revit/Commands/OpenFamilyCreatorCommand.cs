using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using FamilyForge.Revit.UI;

namespace FamilyForge.Revit.Commands
{
    /// <summary>Opens a modeless Family Creator window. Several can be open at once.</summary>
    [Transaction(TransactionMode.Manual)]
    public class OpenFamilyCreatorCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            App.Dispatcher.Initialize();
            var win = new FamilyCreatorWindow(data.Application);
            win.Show();
            return Result.Succeeded;
        }
    }
}
