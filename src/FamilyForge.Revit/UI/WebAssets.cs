using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace FamilyForge.Revit.UI
{
    /// <summary>
    /// Serves minified, compressed, XOR-masked web UI assets directly from the embedded FamilyForge.WebPak resource
    /// so no plain-text HTML/JS/CSS files sit on disk.
    /// </summary>
    internal static class WebAssets
    {
        private const string PakKey = "FF2_WebPak_Key_9c4e71a83b2d5f06e1";
        private static readonly object Sync = new object();
        private static Dictionary<string, byte[]> _files;

        private static Dictionary<string, byte[]> EnsureLoaded()
        {
            if (_files != null) return _files;
            lock (Sync)
            {
                if (_files != null) return _files;
                var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("FamilyForge.WebPak"))
                {
                    if (s == null) throw new InvalidOperationException("Embedded web UI resource (FamilyForge.WebPak) is missing.");
                    byte[] data;
                    using (var ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                    byte[] key = Encoding.UTF8.GetBytes(PakKey);
                    for (int i = 0; i < data.Length; i++)
                    {
                        int m = (key[i % key.Length] + ((i * 31 + 17) & 0xFF)) & 0xFF;
                        data[i] = (byte)(data[i] ^ m);
                    }
                    using (var gzIn = new MemoryStream(data))
                    using (var gz = new GZipStream(gzIn, CompressionMode.Decompress))
                    using (var raw = new MemoryStream())
                    {
                        gz.CopyTo(raw);
                        raw.Position = 0;
                        using (var br = new BinaryReader(raw, Encoding.UTF8))
                        {
                            int count = br.ReadInt32();
                            for (int i = 0; i < count; i++)
                            {
                                int pLen = br.ReadInt32();
                                string path = Encoding.UTF8.GetString(br.ReadBytes(pLen));
                                int cLen = br.ReadInt32();
                                map[path] = br.ReadBytes(cLen);
                            }
                        }
                    }
                }
                _files = map;
                return _files;
            }
        }

        public static byte[] GetBytes(string relPath)
        {
            string key = (relPath ?? "").TrimStart('/', '\\').Replace('\\', '/');
            if (string.IsNullOrEmpty(key)) key = "index.html";
            return EnsureLoaded().TryGetValue(key, out var b) ? b : null;
        }

        public static string GetText(string relPath)
        {
            var b = GetBytes(relPath);
            if (b == null) throw new FileNotFoundException("Embedded web asset not found: " + relPath);
            return Encoding.UTF8.GetString(b);
        }

        public static void Serve(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs args)
        {
            string rel;
            try { rel = Uri.UnescapeDataString(new Uri(args.Request.Uri).AbsolutePath).TrimStart('/'); }
            catch { rel = "index.html"; }
            if (string.IsNullOrEmpty(rel)) rel = "index.html";

            var bytes = GetBytes(rel);
            if (bytes == null)
            {
                args.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
                return;
            }
            string headers = "Content-Type: " + Mime(rel) + "\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store";
            args.Response = env.CreateWebResourceResponse(new MemoryStream(bytes, writable: false), 200, "OK", headers);
        }

        private static string Mime(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            switch (ext)
            {
                case ".html": return "text/html; charset=utf-8";
                case ".js":
                case ".mjs": return "text/javascript; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".woff2": return "font/woff2";
                default: return "application/octet-stream";
            }
        }
    }
}
