using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using FamilyForge.Revit.RevitOps;

namespace FamilyForge.Revit
{
    public class App : IExternalApplication
    {
        public static RevitDispatcher Dispatcher { get; } = new RevitDispatcher();
        public static string AssemblyFolder => Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

        public Result OnStartup(UIControlledApplication app)
        {
#if NETFRAMEWORK
            // .NET Framework 4.8 (Revit 2022-2024) may default to old TLS for the API providers.
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
#endif
            Dispatcher.Initialize();

            const string tab = "FamilyForge";
            try { app.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { /* tab exists */ }
            var panel = app.CreateRibbonPanel(tab, "AI Families");
            var data = new PushButtonData("FamilyForge.Creator", "Family\nCreator", Assembly.GetExecutingAssembly().Location,
                typeof(Commands.OpenFamilyCreatorCommand).FullName)
            {
                ToolTip = "Create and preview Revit families from a description, sketch or reference image.",
                LargeImage = Icon(32),
                Image = Icon(16),
            };
            panel.AddItem(data);
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;

        /// <summary>Drawn in code so the add-in ships without image files: an isometric box with a spark.</summary>
        private static ImageSource Icon(int size)
        {
            var dv = new DrawingVisual();
            double s = size / 32.0;
            using (var dc = dv.RenderOpen())
            {
                var top = new StreamGeometry();
                using (var g = top.Open()) { g.BeginFigure(new Point(16 * s, 4 * s), true, true); g.PolyLineTo(new[] { new Point(28 * s, 10 * s), new Point(16 * s, 16 * s), new Point(4 * s, 10 * s) }, true, true); }
                var left = new StreamGeometry();
                using (var g = left.Open()) { g.BeginFigure(new Point(4 * s, 10 * s), true, true); g.PolyLineTo(new[] { new Point(16 * s, 16 * s), new Point(16 * s, 29 * s), new Point(4 * s, 23 * s) }, true, true); }
                var right = new StreamGeometry();
                using (var g = right.Open()) { g.BeginFigure(new Point(16 * s, 16 * s), true, true); g.PolyLineTo(new[] { new Point(28 * s, 10 * s), new Point(28 * s, 23 * s), new Point(16 * s, 29 * s) }, true, true); }
                var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x1F, 0x2A, 0x44)), Math.Max(1, 1.2 * s));
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xF2, 0xB7, 0x05)), pen, top);
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x33, 0x4F, 0x9B)), pen, left);
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x70, 0x66, 0xA9)), pen, right);
                if (size >= 32) dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(0xE0, 0x4E, 0x8A)), 2 * s), new Point(25 * s, 6 * s), 3.2 * s, 3.2 * s);
            }
            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            return bmp;
        }
    }
}
