using System;
using System.Linq;

namespace FamilyForge.Setup
{
    /// <summary>
    /// FamilyForge installer. Without arguments it opens the setup window.
    /// /silent installs for every Revit found (keeps the current AI settings); /silent /uninstall removes it.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase));
            bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
            if (silent) return Silent(uninstall);
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            return app.Run(new SetupWindow());
        }

        private static int Silent(bool uninstall)
        {
            try
            {
                using (var zip = SetupCore.OpenPayload())
                {
                    var years = SetupCore.PayloadYears(zip);
                    if (uninstall) { foreach (var y in years) SetupCore.UninstallYear(y); return 0; }
                    var targets = years.Where(SetupCore.RevitFound).ToList();
                    if (targets.Count == 0) targets = years;
                    foreach (var y in targets) SetupCore.InstallYear(zip, y);
                    return 0;
                }
            }
            catch { return 1; }
        }
    }
}
