using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RgbLite
{
    public sealed class EffectParam
    {
        public string Property;
        public string Label;
        public string Type; // color, number, combobox, boolean
        public string DefaultValue;
        public double Min;
        public double Max;
        public string[] Values;
        public string CurrentValue;
    }

    public sealed class EffectItem
    {
        public const string KeyBuiltInSolid = "__builtin_solid__";
        public const string KeyBuiltInOff   = "__builtin_off__";

        public string RelativeKey { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string FilePath { get; set; }
        public bool IsBuiltInSolid { get; set; }
        public bool IsBuiltInOff { get; set; }
        public List<EffectParam> Params { get; set; }

        public EffectItem()
        {
            Params = new List<EffectParam>();
        }

        public override string ToString() { return Name; }
    }

    public static class EffectCatalog
    {
        static readonly Regex TitleRx = new Regex(@"<title>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        static readonly Regex MetaTagRx = new Regex(@"<meta\s+([^>]+)/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        static readonly Regex AttrRx = new Regex(@"([a-zA-Z0-9_-]+)\s*=\s*""([^""]*)""", RegexOptions.Singleline);

        public static List<EffectItem> Scan(string effectsRootDir)
        {
            var list = new List<EffectItem>();

            list.Add(new EffectItem
            {
                RelativeKey = EffectItem.KeyBuiltInSolid,
                Name = "★ 纯色常亮 (极省模式)",
                Description = "不启动 WebView2，常驻仅 ~20 MB 内存",
                IsBuiltInSolid = true
            });
            list.Add(new EffectItem
            {
                RelativeKey = EffectItem.KeyBuiltInOff,
                Name = "★ 一键关灯",
                Description = "关闭全部机箱与内存灯光",
                IsBuiltInOff = true
            });

            if (string.IsNullOrEmpty(effectsRootDir) || !Directory.Exists(effectsRootDir))
                return list;

            string normRoot = effectsRootDir.TrimEnd('\\', '/');
            string[] files;
            try
            {
                files = Directory.GetFiles(normRoot, "*.html", SearchOption.AllDirectories);
            }
            catch
            {
                return list;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string path in files)
            {
                try
                {
                    string head = ReadHeadText(path, 8192);
                    var item = ParseEffectMeta(path, normRoot, head);
                    if (item != null) list.Add(item);
                }
                catch { }
            }

            return list;
        }

        public static EffectItem FindByKeyOrName(List<EffectItem> catalog, string effectKey, string fallbackName)
        {
            if (catalog == null || catalog.Count == 0) return null;

            if (!string.IsNullOrEmpty(effectKey))
            {
                foreach (var e in catalog)
                {
                    if (string.Equals(e.RelativeKey, effectKey, StringComparison.OrdinalIgnoreCase))
                        return e;
                }
                string fileNameOnly = Path.GetFileName(effectKey);
                if (!string.IsNullOrEmpty(fileNameOnly))
                {
                    foreach (var e in catalog)
                    {
                        if (!string.IsNullOrEmpty(e.FilePath) &&
                            string.Equals(Path.GetFileName(e.FilePath), fileNameOnly, StringComparison.OrdinalIgnoreCase))
                            return e;
                    }
                }
            }

            if (!string.IsNullOrEmpty(fallbackName))
            {
                foreach (var e in catalog)
                {
                    if (string.Equals(e.Name, fallbackName, StringComparison.OrdinalIgnoreCase))
                        return e;
                }
            }
            return null;
        }

        static string ReadHeadText(string path, int maxBytes)
        {
            using (var fs = File.OpenRead(path))
            {
                int toRead = (int)Math.Min(maxBytes, fs.Length);
                byte[] buf = new byte[toRead];
                int n = fs.Read(buf, 0, toRead);
                return Encoding.UTF8.GetString(buf, 0, n);
            }
        }

        public static EffectItem ParseEffectMeta(string path, string rootDir, string headText)
        {
            string fallbackName = Path.GetFileNameWithoutExtension(path);
            string title = fallbackName;
            var tm = TitleRx.Match(headText);
            if (tm.Success && !string.IsNullOrWhiteSpace(tm.Groups[1].Value))
                title = tm.Groups[1].Value.Trim();

            string relKey = path;
            if (!string.IsNullOrEmpty(rootDir) && path.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
                relKey = path.Substring(rootDir.Length).TrimStart('\\', '/').Replace('\\', '/');

            var item = new EffectItem
            {
                RelativeKey = relKey,
                Name = title,
                FilePath = path,
                Description = ""
            };

            int headEnd = headText.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            string scanRegion = headEnd > 0 ? headText.Substring(0, headEnd) : headText;

            foreach (Match m in MetaTagRx.Matches(scanRegion))
            {
                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match am in AttrRx.Matches(m.Groups[1].Value))
                    attrs[am.Groups[1].Value] = am.Groups[2].Value;

                if (attrs.ContainsKey("description"))
                {
                    item.Description = attrs["description"];
                    continue;
                }

                string prop;
                if (!attrs.TryGetValue("property", out prop) || string.IsNullOrWhiteSpace(prop))
                    continue;

                string type = attrs.ContainsKey("type") ? attrs["type"].ToLowerInvariant() : "number";
                string label = attrs.ContainsKey("label") && !string.IsNullOrWhiteSpace(attrs["label"]) ? attrs["label"] : prop;
                string defVal = attrs.ContainsKey("default") ? attrs["default"] : "";
                double min = 0, max = 100;
                if (attrs.ContainsKey("min")) double.TryParse(attrs["min"], out min);
                if (attrs.ContainsKey("max")) double.TryParse(attrs["max"], out max);

                string[] values = null;
                if (attrs.ContainsKey("values") && !string.IsNullOrWhiteSpace(attrs["values"]))
                {
                    values = attrs["values"].Split(',');
                    for (int i = 0; i < values.Length; i++) values[i] = values[i].Trim();
                }

                item.Params.Add(new EffectParam
                {
                    Property = prop,
                    Label = label,
                    Type = type,
                    DefaultValue = defVal,
                    CurrentValue = defVal,
                    Min = min,
                    Max = max,
                    Values = values
                });
            }

            return item;
        }
    }
}
