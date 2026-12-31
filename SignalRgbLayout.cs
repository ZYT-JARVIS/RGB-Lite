using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace RgbLite
{
    /// <summary>
    /// Unified in-memory component used by canvas rendering and hardware plugins.
    /// Persisted cleanly across 3 layers:
    ///   1) Components\*.json  — standard SignalRGB-compatible LED geometry files
    ///   2) devices.json       — controller channel wiring, order, ModelFile refs, per-device brightness/enabled
    ///   3) layout.json        — pure canvas spatial transforms (X, Y, Scale, Rotation, Flipped)
    /// </summary>
    public sealed class LedComponent
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; } // "yico", "ram", or external plugin Kind
        public int Channel { get; set; } // 1..8 for YICO
        public byte SmbusAddr { get; set; } // 0x71 / 0x73 for RAM
        public string ModelFile { get; set; } // Relative filename under Components\ (e.g. "20LED_通用.json")
        public bool ModelMissing { get; set; } // Runtime-only indicator if referenced ModelFile was removed
        public int Width { get; set; }
        public int Height { get; set; }
        public int LedCount { get; set; }
        public List<int[]> LocalCoords { get; set; } // [lx, ly]
        public double X { get; set; }
        public double Y { get; set; }
        public double Scale { get; set; }
        public double Rotation { get; set; } // degrees 0..359
        public bool Flipped { get; set; }
        public int Brightness { get; set; }
        public bool Enabled { get; set; }

        public LedComponent()
        {
            LocalCoords = new List<int[]>();
            Scale = 1.0;
            Brightness = 100;
            Enabled = true;
            ModelFile = "";
        }

        public List<double[]> GetCanvasCoords()
        {
            var result = new List<double[]>(LedCount);
            double w = Math.Max(1, Width);
            double h = Math.Max(1, Height);
            double cxLocal = (w - 1) / 2.0;
            double cyLocal = (h - 1) / 2.0;
            double rad = Rotation * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);

            double centerX = X + (w * Scale) / 2.0;
            double centerY = Y + (h * Scale) / 2.0;

            for (int i = 0; i < LedCount; i++)
            {
                double lx = i < LocalCoords.Count ? LocalCoords[i][0] : i;
                double ly = i < LocalCoords.Count ? LocalCoords[i][1] : 0;
                if (Flipped) lx = (w - 1) - lx;

                double dx = (lx - cxLocal) * Scale;
                double dy = (ly - cyLocal) * Scale;
                double rx = dx * cos - dy * sin;
                double ry = dx * sin + dy * cos;

                double gx = Math.Max(0, Math.Min(319, centerX + rx));
                double gy = Math.Max(0, Math.Min(199, centerY + ry));
                result.Add(new double[] { Math.Round(gx, 1), Math.Round(gy, 1) });
            }
            return result;
        }
    }

    // =========================================================================
    // Layer 2 on-disk DTO: devices.json (channel wiring & model references only)
    // =========================================================================
    public sealed class DeviceEntryDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public int Channel { get; set; }
        public byte SmbusAddr { get; set; }
        public string ModelFile { get; set; }
        public int LedCount { get; set; }
        public int Brightness { get; set; }
        public bool Enabled { get; set; }

        public DeviceEntryDto()
        {
            ModelFile = "";
            Brightness = 100;
            Enabled = true;
        }
    }

    public sealed class DeviceConfigFile
    {
        public int SchemaVersion { get; set; }
        public List<DeviceEntryDto> Devices { get; set; }

        public DeviceConfigFile()
        {
            SchemaVersion = ChassisLayout.CurrentSchemaVersion;
            Devices = new List<DeviceEntryDto>();
        }
    }

    // =========================================================================
    // Layer 3 on-disk DTO: layout.json (pure canvas spatial layout only)
    // =========================================================================
    public sealed class LayoutItemDto
    {
        public string Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Scale { get; set; }
        public double Rotation { get; set; }
        public bool Flipped { get; set; }
    }

    public sealed class CanvasLayoutFile
    {
        public int SchemaVersion { get; set; }
        public string LayoutName { get; set; }
        public List<LayoutItemDto> Items { get; set; }

        public CanvasLayoutFile()
        {
            SchemaVersion = ChassisLayout.CurrentSchemaVersion;
            LayoutName = "机箱";
            Items = new List<LayoutItemDto>();
        }
    }

    public sealed class ChassisLayout
    {
        public const int CurrentSchemaVersion = 3;

        public int SchemaVersion { get; set; }
        public string LayoutName { get; set; }
        public List<LedComponent> Components { get; set; }

        public ChassisLayout()
        {
            SchemaVersion = CurrentSchemaVersion;
            LayoutName = "机箱";
            Components = new List<LedComponent>();
        }

        public int[] GetYicoChannelCounts()
        {
            int[] counts = new int[8];
            foreach (var c in Components)
            {
                if (c.Kind == "yico" && c.Channel >= 1 && c.Channel <= 8)
                    counts[c.Channel - 1] += c.LedCount;
            }
            return counts;
        }

        public int TotalYicoLeds()
        {
            int sum = 0;
            foreach (int n in GetYicoChannelCounts()) sum += n;
            return sum;
        }

        public int TotalRamLeds()
        {
            int sum = 0;
            foreach (var c in Components)
                if (c.Kind == "ram") sum += c.LedCount;
            return sum;
        }

        public static string GetDevicesPath(string baseDir) { return Path.Combine(baseDir, "devices.json"); }
        public static string GetLayoutPath(string baseDir) { return Path.Combine(baseDir, "layout.json"); }
        public static string GetComponentsDir(string baseDir) { return Path.Combine(baseDir, "Components"); }

        /// <summary>
        /// Loads 3-layer storage (Components\*.json + devices.json + layout.json).
        /// If devices.json does not exist yet, imports from SignalRGB registry and saves all 3 standard layers.
        /// </summary>
        public static ChassisLayout LoadOrImport(string baseDir)
        {
            string devPath = GetDevicesPath(baseDir);
            string layPath = GetLayoutPath(baseDir);

            if (File.Exists(devPath))
            {
                var loaded = LoadFromThreeLayers(baseDir, devPath, layPath);
                if (loaded != null) return loaded;
            }

            int exportedModels;
            var imported = ImportFromSignalRgbRegistry(baseDir, ModelConflictPolicy.OverwriteExisting, out exportedModels);
            if (imported.Components.Count > 0)
                imported.SaveToDir(baseDir);
            return imported;
        }

        public static ChassisLayout LoadFromThreeLayers(string baseDir, string devicesPath, string layoutPath)
        {
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var devFile = js.Deserialize<DeviceConfigFile>(File.ReadAllText(devicesPath, Encoding.UTF8));
                if (devFile == null || devFile.Devices == null) return null;

                var layoutMap = new Dictionary<string, LayoutItemDto>(StringComparer.OrdinalIgnoreCase);
                string layoutName = "机箱";
                if (File.Exists(layoutPath))
                {
                    try
                    {
                        var layFile = js.Deserialize<CanvasLayoutFile>(File.ReadAllText(layoutPath, Encoding.UTF8));
                        if (layFile != null)
                        {
                            if (!string.IsNullOrWhiteSpace(layFile.LayoutName)) layoutName = layFile.LayoutName;
                            if (layFile.Items != null)
                            {
                                foreach (var it in layFile.Items)
                                    if (it != null && !string.IsNullOrEmpty(it.Id)) layoutMap[it.Id] = it;
                            }
                        }
                    }
                    catch { }
                }

                var result = new ChassisLayout
                {
                    SchemaVersion = CurrentSchemaVersion,
                    LayoutName = layoutName
                };

                string compDir = GetComponentsDir(baseDir);
                for (int i = 0; i < devFile.Devices.Count; i++)
                {
                    var d = devFile.Devices[i];
                    if (d == null) continue;

                    var comp = new LedComponent
                    {
                        Id = string.IsNullOrEmpty(d.Id) ? Guid.NewGuid().ToString() : d.Id,
                        Name = d.Name ?? "设备",
                        Kind = d.Kind ?? "yico",
                        Channel = d.Channel,
                        SmbusAddr = d.SmbusAddr,
                        ModelFile = d.ModelFile ?? "",
                        LedCount = d.LedCount,
                        Brightness = Math.Max(0, Math.Min(100, d.Brightness)),
                        Enabled = d.Enabled,
                        X = 40 + (i % 6) * 40,
                        Y = 40 + (i / 6) * 40,
                        Scale = 3.0,
                        Rotation = 0
                    };

                    LayoutItemDto pos;
                    if (layoutMap.TryGetValue(comp.Id, out pos))
                    {
                        comp.X = pos.X;
                        comp.Y = pos.Y;
                        comp.Scale = pos.Scale > 0 ? pos.Scale : 3.0;
                        comp.Rotation = NormalizeDeg(pos.Rotation);
                        comp.Flipped = pos.Flipped;
                    }

                    ResolveGeometryForComponent(comp, compDir);
                    result.Components.Add(comp);
                }

                return result;
            }
            catch
            {
                return null;
            }
        }

        static void ResolveGeometryForComponent(LedComponent comp, string compDir)
        {
            if (comp == null) return;
            comp.ModelMissing = false;

            // Fixed built-in geometry for ENE DDR5 RAM (matches SignalRGB ENE_RAM.js reversed order)
            if (string.Equals(comp.Kind, "ram", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(comp.ModelFile))
            {
                int n = comp.LedCount > 0 ? comp.LedCount : 8;
                comp.LedCount = n;
                comp.Width = n;
                comp.Height = 1;
                comp.LocalCoords = new List<int[]>(n);
                for (int i = 0; i < n; i++) comp.LocalCoords.Add(new int[] { (n - 1) - i, 0 });
                return;
            }

            if (!string.IsNullOrWhiteSpace(comp.ModelFile))
            {
                string modelPath = Path.IsPathRooted(comp.ModelFile)
                    ? comp.ModelFile
                    : Path.Combine(compDir, comp.ModelFile);
                var model = ComponentLibrary.LoadFromFile(modelPath);
                if (model != null && model.LedCoordinates != null && model.LedCoordinates.Count > 0)
                {
                    comp.Width = model.Width;
                    comp.Height = model.Height;
                    comp.LedCount = model.LedCount;
                    comp.LocalCoords = model.LedCoordinates;
                    return;
                }
                comp.ModelMissing = true;
            }

            // Fallback linear strip if ModelFile is missing so hardware dispatch never crashes
            int fallbackCount = Math.Max(1, comp.LedCount);
            comp.LedCount = fallbackCount;
            comp.Width = fallbackCount;
            comp.Height = 1;
            comp.LocalCoords = new List<int[]>(fallbackCount);
            for (int i = 0; i < fallbackCount; i++) comp.LocalCoords.Add(new int[] { i, 0 });
        }

        /// <summary>
        /// Re-reads all Components\*.json referenced by devices without altering canvas positions or brightness.
        /// </summary>
        public int ReloadModelsFromDisk(string baseDir)
        {
            string compDir = GetComponentsDir(baseDir);
            int reloaded = 0;
            foreach (var c in Components)
            {
                if (!string.IsNullOrWhiteSpace(c.ModelFile))
                {
                    ResolveGeometryForComponent(c, compDir);
                    if (!c.ModelMissing) reloaded++;
                }
            }
            return reloaded;
        }

        public DeviceConfigFile ToDeviceConfigFile()
        {
            var f = new DeviceConfigFile { SchemaVersion = CurrentSchemaVersion };
            foreach (var c in Components)
            {
                f.Devices.Add(new DeviceEntryDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    Kind = c.Kind,
                    Channel = c.Channel,
                    SmbusAddr = c.SmbusAddr,
                    ModelFile = c.ModelFile ?? "",
                    LedCount = c.LedCount,
                    Brightness = c.Brightness,
                    Enabled = c.Enabled
                });
            }
            return f;
        }

        public CanvasLayoutFile ToCanvasLayoutFile()
        {
            var f = new CanvasLayoutFile
            {
                SchemaVersion = CurrentSchemaVersion,
                LayoutName = string.IsNullOrWhiteSpace(LayoutName) ? "机箱" : LayoutName
            };
            foreach (var c in Components)
            {
                f.Items.Add(new LayoutItemDto
                {
                    Id = c.Id,
                    X = Math.Round(c.X, 1),
                    Y = Math.Round(c.Y, 1),
                    Scale = Math.Round(c.Scale, 2),
                    Rotation = NormalizeDeg(c.Rotation),
                    Flipped = c.Flipped
                });
            }
            return f;
        }

        /// <summary>
        /// Saves both devices.json (Layer 2) and layout.json (Layer 3). Never clobbers Components\*.json.
        /// </summary>
        public void SaveToDir(string baseDir)
        {
            try
            {
                SchemaVersion = CurrentSchemaVersion;
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(GetDevicesPath(baseDir), JsonPrettyPrint.Format(js.Serialize(ToDeviceConfigFile())), Encoding.UTF8);
                File.WriteAllText(GetLayoutPath(baseDir), JsonPrettyPrint.Format(js.Serialize(ToCanvasLayoutFile())), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// Saves only layout.json (Layer 3) when dragging / rotating / scaling on canvas.
        /// </summary>
        public void SaveLayoutOnly(string baseDir)
        {
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(GetLayoutPath(baseDir), JsonPrettyPrint.Format(js.Serialize(ToCanvasLayoutFile())), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// Pre-scans SignalRGB registry to find which Components\*.json filenames already exist locally.
        /// </summary>
        public static List<string> FindExistingRegistryModelConflicts(string baseDir)
        {
            var conflicts = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string compDir = GetComponentsDir(baseDir);
            if (!Directory.Exists(compDir)) return conflicts;

            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                using (var devsKey = Registry.CurrentUser.OpenSubKey(@"Software\WhirlwindFX\SignalRgb\devices"))
                {
                    if (devsKey == null) return conflicts;
                    foreach (string devName in devsKey.GetSubKeyNames())
                    {
                        if (!devName.StartsWith("1368:6079:", StringComparison.OrdinalIgnoreCase) &&
                            !devName.StartsWith("1368:6078:", StringComparison.OrdinalIgnoreCase) &&
                            !devName.StartsWith("1368:6077:", StringComparison.OrdinalIgnoreCase))
                            continue;

                        using (var dk = devsKey.OpenSubKey(devName))
                        {
                            if (dk == null) continue;
                            for (int ch = 1; ch <= 8; ch++)
                            {
                                string chJson = dk.GetValue("Channel " + ch) as string;
                                if (string.IsNullOrWhiteSpace(chJson)) continue;
                                var arr = js.Deserialize<object[]>(chJson);
                                if (arr == null) continue;

                                int idxInCh = 0;
                                foreach (object itemObj in arr)
                                {
                                    var dict = itemObj as Dictionary<string, object>;
                                    if (dict == null) continue;
                                    string dispName = GetStr(dict, "DisplayName", "CH" + ch + " 设备");
                                    string fileName = ComponentLibrary.SanitizeFileName(dispName) + ".json";
                                    if (seen.Add(fileName) && File.Exists(Path.Combine(compDir, fileName)))
                                        conflicts.Add(fileName);
                                    idxInCh++;
                                }
                            }
                        }
                        break;
                    }
                }
            }
            catch { }
            return conflicts;
        }

        /// <summary>
        /// Imports devices, channels, and canvas transforms from SignalRGB registry, and automatically writes
        /// deduplicated standard SignalRGB JSON files into Components\*.json so RgbLite becomes 100% standalone.
        /// </summary>
        public static ChassisLayout ImportFromSignalRgbRegistry(string baseDir, ModelConflictPolicy conflictPolicy, out int exportedModelCount)
        {
            exportedModelCount = 0;
            var layout = new ChassisLayout { LayoutName = "机箱", SchemaVersion = CurrentSchemaVersion };
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            string compDir = GetComponentsDir(baseDir);

            // 1. Read position transforms from HKCU\Software\WhirlwindFX\SignalRgb\layouts\<name>
            var transforms = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var layoutsKey = Registry.CurrentUser.OpenSubKey(@"Software\WhirlwindFX\SignalRgb\layouts"))
                {
                    if (layoutsKey != null)
                    {
                        string targetLayout = "机箱";
                        string[] names = layoutsKey.GetSubKeyNames();
                        if (Array.IndexOf(names, targetLayout) < 0 && names.Length > 0)
                            targetLayout = names[0];
                        layout.LayoutName = targetLayout;

                        using (var lk = layoutsKey.OpenSubKey(targetLayout))
                        {
                            if (lk != null)
                            {
                                foreach (string valName in lk.GetValueNames())
                                {
                                    byte[] raw = lk.GetValue(valName) as byte[];
                                    if (raw == null || raw.Length < 10) continue;
                                    string u16 = Encoding.Unicode.GetString(raw);
                                    int start = u16.IndexOf('{');
                                    int end = u16.LastIndexOf('}');
                                    if (start >= 0 && end > start)
                                    {
                                        string json = u16.Substring(start, end - start + 1);
                                        var obj = js.Deserialize<Dictionary<string, object>>(json);
                                        if (obj != null) transforms[valName] = obj;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // Track unique models exported to Components\*.json during this import
            var exportedBySig = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // 2. Read YICO controller channels (1368:6079:*)
            try
            {
                using (var devsKey = Registry.CurrentUser.OpenSubKey(@"Software\WhirlwindFX\SignalRgb\devices"))
                {
                    if (devsKey != null)
                    {
                        foreach (string devName in devsKey.GetSubKeyNames())
                        {
                            if (!devName.StartsWith("1368:6079:", StringComparison.OrdinalIgnoreCase) &&
                                !devName.StartsWith("1368:6078:", StringComparison.OrdinalIgnoreCase) &&
                                !devName.StartsWith("1368:6077:", StringComparison.OrdinalIgnoreCase))
                                continue;

                            using (var dk = devsKey.OpenSubKey(devName))
                            {
                                if (dk == null) continue;
                                for (int ch = 1; ch <= 8; ch++)
                                {
                                    string chJson = dk.GetValue("Channel " + ch) as string;
                                    if (string.IsNullOrWhiteSpace(chJson)) continue;
                                    var arr = js.Deserialize<object[]>(chJson);
                                    if (arr == null) continue;

                                    int idxInCh = 0;
                                    foreach (object itemObj in arr)
                                    {
                                        var dict = itemObj as Dictionary<string, object>;
                                        if (dict == null) continue;

                                        string compId = GetStr(dict, "ComponentId", "yico_ch" + ch + "_" + idxInCh);
                                        string dispName = GetStr(dict, "DisplayName", "CH" + ch + " 设备");
                                        string brand = GetStr(dict, "Brand", "");
                                        string cat = GetStr(dict, "Type", "custom");
                                        int w = GetInt(dict, "Width", 10);
                                        int h = GetInt(dict, "Height", 10);
                                        int ledCount = GetInt(dict, "LedCount", 0);

                                        var coords = new List<int[]>();
                                        var rawCoords = dict.ContainsKey("LedCoordinates") ? dict["LedCoordinates"] as IList : null;
                                        if (rawCoords != null)
                                        {
                                            foreach (object ptObj in rawCoords)
                                            {
                                                var pt = ptObj as IList;
                                                if (pt != null && pt.Count >= 2)
                                                    coords.Add(new int[] { Convert.ToInt32(pt[0]), Convert.ToInt32(pt[1]) });
                                            }
                                        }
                                        if (ledCount <= 0) ledCount = coords.Count;
                                        if (ledCount <= 0) continue;

                                        // Deduplicate & export standard SignalRGB JSON to Components\
                                        string sig = ComponentLibrary.BuildGeometrySignature(dispName, w, h, coords);
                                        string modelFile;
                                        if (!exportedBySig.TryGetValue(sig, out modelFile))
                                        {
                                            var modelObj = new ComponentModel
                                            {
                                                DisplayName = dispName,
                                                Brand = brand,
                                                Category = cat,
                                                Width = Math.Max(1, w),
                                                Height = Math.Max(1, h),
                                                LedCount = ledCount,
                                                LedCoordinates = coords
                                            };
                                            modelFile = ComponentLibrary.SaveModelWithPolicy(modelObj, compDir, conflictPolicy);
                                            exportedBySig[sig] = modelFile;
                                            exportedModelCount++;
                                        }

                                        var comp = new LedComponent
                                        {
                                            Id = compId,
                                            Name = string.Format("CH{0} · {1}", ch, dispName),
                                            Kind = "yico",
                                            Channel = ch,
                                            ModelFile = modelFile,
                                            Width = Math.Max(1, w),
                                            Height = Math.Max(1, h),
                                            LedCount = ledCount,
                                            LocalCoords = coords,
                                            X = 30 + (ch - 1) * 35,
                                            Y = 40 + idxInCh * 35,
                                            Scale = 3.0
                                        };
                                        if (conflictPolicy == ModelConflictPolicy.KeepExistingFile)
                                            ResolveGeometryForComponent(comp, compDir);
                                        ApplyTransform(comp, transforms, compId);
                                        layout.Components.Add(comp);
                                        idxInCh++;
                                    }
                                }
                            }
                            break;
                        }
                    }
                }
            }
            catch { }

            // 3. Add Gloway DDR5 RAM sticks (I2CBUS:113 -> 0x71, I2CBUS:115 -> 0x73)
            var ramSpecs = new[]
            {
                new { Key = "I2CBUS:113", Addr = (byte)0x71, Name = "内存 #1 (0x71)" },
                new { Key = "I2CBUS:115", Addr = (byte)0x73, Name = "内存 #2 (0x73)" }
            };
            for (int r = 0; r < ramSpecs.Length; r++)
            {
                var spec = ramSpecs[r];
                int ledCount = 8;
                var coords = new List<int[]>();
                for (int i = 0; i < ledCount; i++) coords.Add(new int[] { (ledCount - 1) - i, 0 });
                var ramComp = new LedComponent
                {
                    Id = spec.Key,
                    Name = spec.Name,
                    Kind = "ram",
                    SmbusAddr = spec.Addr,
                    ModelFile = "",
                    Width = ledCount,
                    Height = 1,
                    LedCount = ledCount,
                    LocalCoords = coords,
                    X = 124 + r * 12,
                    Y = 97,
                    Scale = 5.6,
                    Rotation = 270
                };
                ApplyTransform(ramComp, transforms, spec.Key);
                layout.Components.Add(ramComp);
            }

            return layout;
        }

        static void ApplyTransform(LedComponent comp, Dictionary<string, Dictionary<string, object>> transforms, string key)
        {
            Dictionary<string, object> t;
            if (!transforms.TryGetValue(key, out t)) return;
            comp.X = GetDouble(t, "x", comp.X);
            comp.Y = GetDouble(t, "y", comp.Y);
            comp.Scale = GetDouble(t, "scale", comp.Scale);
            comp.Rotation = NormalizeDeg(GetDouble(t, "rotation", comp.Rotation));
            comp.Flipped = GetBool(t, "flipped", comp.Flipped);
            comp.Brightness = GetInt(t, "brightness", 100);
        }

        public static double NormalizeDeg(double deg)
        {
            double r = deg % 360.0;
            if (r < 0) r += 360.0;
            return Math.Round(r, 1);
        }

        static string GetStr(Dictionary<string, object> d, string k, string def)
        {
            object v; return (d.TryGetValue(k, out v) && v != null) ? v.ToString() : def;
        }
        static int GetInt(Dictionary<string, object> d, string k, int def)
        {
            object v; try { return (d.TryGetValue(k, out v) && v != null) ? Convert.ToInt32(v) : def; } catch { return def; }
        }
        static double GetDouble(Dictionary<string, object> d, string k, double def)
        {
            object v; try { return (d.TryGetValue(k, out v) && v != null) ? Convert.ToDouble(v) : def; } catch { return def; }
        }
        static bool GetBool(Dictionary<string, object> d, string k, bool def)
        {
            object v; try { return (d.TryGetValue(k, out v) && v != null) ? Convert.ToBoolean(v) : def; } catch { return def; }
        }
    }

    /// <summary>
    /// Portable configuration bundle (.rgblite.json) packing all 3 layers (Components + devices + layout) and presets.
    /// </summary>
    public sealed class RgbPortableConfig
    {
        public int FormatVersion { get; set; }
        public string ExportedAt { get; set; }
        public DeviceConfigFile Devices { get; set; }
        public CanvasLayoutFile Canvas { get; set; }
        public Dictionary<string, ComponentModel> Models { get; set; }
        public List<EffectPreset> Presets { get; set; }
        public List<LayoutPreset> LayoutPresets { get; set; }

        public RgbPortableConfig()
        {
            FormatVersion = 3;
            ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Models = new Dictionary<string, ComponentModel>();
        }

        public static void ExportToFile(string path, string baseDir, ChassisLayout layout, List<EffectPreset> presets, List<LayoutPreset> layoutPresets = null)
        {
            var models = new Dictionary<string, ComponentModel>(StringComparer.OrdinalIgnoreCase);
            string compDir = ChassisLayout.GetComponentsDir(baseDir);

            foreach (var c in layout.Components)
            {
                if (string.IsNullOrWhiteSpace(c.ModelFile)) continue;
                if (models.ContainsKey(c.ModelFile)) continue;

                string modelPath = Path.IsPathRooted(c.ModelFile) ? c.ModelFile : Path.Combine(compDir, c.ModelFile);
                var m = ComponentLibrary.LoadFromFile(modelPath);
                if (m == null)
                {
                    m = new ComponentModel
                    {
                        DisplayName = Path.GetFileNameWithoutExtension(c.ModelFile),
                        Width = c.Width,
                        Height = c.Height,
                        LedCount = c.LedCount,
                        LedCoordinates = c.LocalCoords
                    };
                }
                else
                {
                    m.SourcePath = null;
                }
                models[c.ModelFile] = m;
            }

            var bundle = new RgbPortableConfig
            {
                FormatVersion = 3,
                ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Devices = layout.ToDeviceConfigFile(),
                Canvas = layout.ToCanvasLayoutFile(),
                Models = models,
                Presets = presets,
                LayoutPresets = layoutPresets
            };
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            File.WriteAllText(path, JsonPrettyPrint.Format(js.Serialize(bundle)), Encoding.UTF8);
        }

        public static bool ImportFromFile(string path, string baseDir, out ChassisLayout layout, out List<EffectPreset> presets, out List<LayoutPreset> layoutPresets, out string error)
        {
            layout = null;
            presets = null;
            layoutPresets = null;
            error = null;
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

                var bundle = js.Deserialize<RgbPortableConfig>(text);
                if (bundle != null && bundle.Devices != null && bundle.Devices.Devices != null && bundle.Devices.Devices.Count > 0)
                {
                    string compDir = ChassisLayout.GetComponentsDir(baseDir);
                    if (bundle.Models != null)
                    {
                        foreach (var kv in bundle.Models)
                        {
                            if (kv.Value != null && kv.Value.LedCoordinates != null && kv.Value.LedCoordinates.Count > 0)
                                ComponentLibrary.SaveModelJson(compDir, kv.Value, kv.Key);
                        }
                    }

                    File.WriteAllText(ChassisLayout.GetDevicesPath(baseDir), JsonPrettyPrint.Format(js.Serialize(bundle.Devices)), Encoding.UTF8);
                    if (bundle.Canvas != null)
                        File.WriteAllText(ChassisLayout.GetLayoutPath(baseDir), JsonPrettyPrint.Format(js.Serialize(bundle.Canvas)), Encoding.UTF8);

                    layout = ChassisLayout.LoadFromThreeLayers(baseDir, ChassisLayout.GetDevicesPath(baseDir), ChassisLayout.GetLayoutPath(baseDir));
                    presets = bundle.Presets;
                    layoutPresets = bundle.LayoutPresets;
                    return layout != null && layout.Components.Count > 0;
                }

                error = "配置文件格式不兼容或未找到有效的设备数据（请使用新版导出文件或从 SignalRGB 注册表导入）。";
                return false;
            }
            catch (Exception ex)
            {
                error = "解析配置文件失败: " + ex.Message;
                return false;
            }
        }
    }

    public enum ModelConflictPolicy
    {
        ReuseIfIdenticalElseRename,
        OverwriteExisting,
        SaveAsNewFile,
        KeepExistingFile
    }

    /// <summary>
    /// Standard SignalRGB Components\*.json geometry model.
    /// </summary>
    public sealed class ComponentModel
    {
        public string DisplayName { get; set; }
        public string Brand { get; set; }
        public string Category { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int LedCount { get; set; }
        public List<int[]> LedCoordinates { get; set; }
        public string SourcePath { get; set; }
        public bool IsLocal { get; set; }

        public override string ToString()
        {
            string tag = IsLocal ? "[本地] " : "";
            return string.Format("{0}{1}  ({2} LED)", tag, DisplayName, LedCount);
        }
    }

    public static class ComponentLibrary
    {
        public static List<string> GetDefaultScanDirs(string configuredDir, string appBaseDir)
        {
            var dirs = new List<string>();
            Action<string> addIfExists = d =>
            {
                if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                {
                    string full = Path.GetFullPath(d).TrimEnd('\\');
                    foreach (string existing in dirs)
                        if (string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)) return;
                    dirs.Add(full);
                }
            };

            if (!string.IsNullOrEmpty(appBaseDir))
            {
                string localDir = ChassisLayout.GetComponentsDir(appBaseDir);
                try { if (!Directory.Exists(localDir)) Directory.CreateDirectory(localDir); } catch { }
                addIfExists(localDir);
            }
            addIfExists(configuredDir);
            addIfExists(RgbAppSettings.DefaultComponentsFolder);

            // Optional fallback: detect SignalRGB's built-in Components library if installed on this PC
            try
            {
                string vortx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VortxEngine");
                if (Directory.Exists(vortx))
                {
                    string[] appDirs = Directory.GetDirectories(vortx, "app-*");
                    Array.Sort(appDirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = appDirs.Length - 1; i >= 0; i--)
                    {
                        string compDir = Path.Combine(appDirs[i], @"Signal-x64\Components");
                        if (Directory.Exists(compDir))
                        {
                            addIfExists(compDir);
                            break;
                        }
                    }
                }
            }
            catch { }

            return dirs;
        }

        public static List<ComponentModel> ScanMultiple(IEnumerable<string> directories, string localComponentsDir)
        {
            var list = new List<ComponentModel>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string localNorm = string.IsNullOrWhiteSpace(localComponentsDir) ? "" : Path.GetFullPath(localComponentsDir).TrimEnd('\\');
            if (directories == null) return list;

            foreach (string dir in directories)
            {
                bool isLocalDir = !string.IsNullOrEmpty(localNorm) &&
                    string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), localNorm, StringComparison.OrdinalIgnoreCase);
                foreach (var m in Scan(dir))
                {
                    m.IsLocal = isLocalDir;
                    string sig = (isLocalDir ? "L|" : "E|") + m.DisplayName + "|" + m.LedCount;
                    string dupKey = m.DisplayName + "|" + m.LedCount;
                    if (isLocalDir)
                    {
                        seen.Add(dupKey);
                        list.Add(m);
                    }
                    else if (seen.Add(dupKey))
                    {
                        list.Add(m);
                    }
                }
            }

            // Sort local Components\*.json models first, then alphabetical
            list.Sort((a, b) =>
            {
                if (a.IsLocal != b.IsLocal) return a.IsLocal ? -1 : 1;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static List<ComponentModel> Scan(string componentsDir)
        {
            var list = new List<ComponentModel>();
            if (string.IsNullOrEmpty(componentsDir) || !Directory.Exists(componentsDir)) return list;

            string[] files;
            try { files = Directory.GetFiles(componentsDir, "*.json", SearchOption.AllDirectories); }
            catch { return list; }

            foreach (string file in files)
            {
                var m = LoadFromFile(file);
                if (m != null) list.Add(m);
            }
            return list;
        }

        public static ComponentModel LoadFromFile(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return null;
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                string rawText = File.ReadAllText(file, Encoding.UTF8);
                string cleanJson = StripBase64ImageField(rawText);
                var dict = js.Deserialize<Dictionary<string, object>>(cleanJson);
                if (dict == null) return null;

                var rawCoords = dict.ContainsKey("LedCoordinates") ? dict["LedCoordinates"] as IList : null;
                if (rawCoords == null || rawCoords.Count == 0) return null;

                var parsedCoords = new List<int[]>(rawCoords.Count);
                foreach (object ptObj in rawCoords)
                {
                    var pt = ptObj as IList;
                    if (pt != null && pt.Count >= 2)
                        parsedCoords.Add(new int[] { Convert.ToInt32(pt[0]), Convert.ToInt32(pt[1]) });
                }
                if (parsedCoords.Count == 0) return null;

                // Respect LedMapping order when present
                var finalCoords = parsedCoords;
                var rawMap = dict.ContainsKey("LedMapping") ? dict["LedMapping"] as IList : null;
                if (rawMap != null && rawMap.Count == parsedCoords.Count)
                {
                    bool identity = true;
                    var mapped = new List<int[]>(parsedCoords.Count);
                    bool valid = true;
                    for (int i = 0; i < rawMap.Count; i++)
                    {
                        int idx = Convert.ToInt32(rawMap[i]);
                        if (idx != i) identity = false;
                        if (idx < 0 || idx >= parsedCoords.Count) { valid = false; break; }
                        mapped.Add(parsedCoords[idx]);
                    }
                    if (valid && !identity) finalCoords = mapped;
                }

                string name = null;
                if (dict.ContainsKey("DisplayName") && dict["DisplayName"] != null) name = dict["DisplayName"].ToString().Trim();
                if (string.IsNullOrEmpty(name) && dict.ContainsKey("ProductName") && dict["ProductName"] != null) name = dict["ProductName"].ToString().Trim();
                if (string.IsNullOrEmpty(name)) name = Path.GetFileNameWithoutExtension(file);

                string brand = dict.ContainsKey("Brand") && dict["Brand"] != null ? dict["Brand"].ToString().Trim() : "";
                string cat = dict.ContainsKey("Type") && dict["Type"] != null ? dict["Type"].ToString().Trim() : "custom";
                int w = dict.ContainsKey("Width") ? Convert.ToInt32(dict["Width"]) : 10;
                int h = dict.ContainsKey("Height") ? Convert.ToInt32(dict["Height"]) : 10;
                int cnt = dict.ContainsKey("LedCount") ? Convert.ToInt32(dict["LedCount"]) : finalCoords.Count;

                return new ComponentModel
                {
                    DisplayName = name,
                    Brand = brand,
                    Category = cat,
                    Width = Math.Max(1, w),
                    Height = Math.Max(1, h),
                    LedCount = cnt > 0 ? cnt : finalCoords.Count,
                    LedCoordinates = finalCoords,
                    SourcePath = file
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Saves a ComponentModel as a standard SignalRGB-compatible Components\*.json file and returns its filename.
        /// </summary>
        public static string SaveModelJson(string componentsDir, ComponentModel model, string preferredFileName)
        {
            if (model == null || model.LedCoordinates == null || model.LedCoordinates.Count == 0) return "";
            if (!Directory.Exists(componentsDir)) Directory.CreateDirectory(componentsDir);

            string fileName = string.IsNullOrWhiteSpace(preferredFileName)
                ? (SanitizeFileName(model.DisplayName) + ".json")
                : SanitizeFileName(Path.GetFileNameWithoutExtension(preferredFileName)) + ".json";
            string targetPath = Path.Combine(componentsDir, fileName);

            int n = model.LedCoordinates.Count;
            int[] mapping = new int[n];
            for (int i = 0; i < n; i++) mapping[i] = i;

            var payload = new Dictionary<string, object>();
            payload["ProductName"] = model.DisplayName;
            payload["DisplayName"] = model.DisplayName;
            payload["Brand"] = string.IsNullOrWhiteSpace(model.Brand) ? "RgbLite" : model.Brand;
            payload["Type"] = string.IsNullOrWhiteSpace(model.Category) ? "custom" : model.Category;
            payload["Width"] = Math.Max(1, model.Width);
            payload["Height"] = Math.Max(1, model.Height);
            payload["LedCount"] = model.LedCount > 0 ? model.LedCount : n;
            payload["LedCoordinates"] = model.LedCoordinates;
            payload["LedMapping"] = mapping;

            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            File.WriteAllText(targetPath, JsonPrettyPrint.Format(js.Serialize(payload)), Encoding.UTF8);
            model.SourcePath = targetPath;
            model.IsLocal = true;
            return fileName;
        }

        /// <summary>
        /// Ensures a model exists inside local RgbLite\Components\*.json and returns its relative filename.
        /// If already in local Components\, keeps its filename directly; otherwise writes a clean standard JSON copy.
        /// </summary>
        public static string EnsureModelInLocalComponents(ComponentModel model, string localComponentsDir)
        {
            if (model == null) return "";
            if (!Directory.Exists(localComponentsDir)) Directory.CreateDirectory(localComponentsDir);

            // Already inside local Components\ directory? Reuse directly!
            if (!string.IsNullOrWhiteSpace(model.SourcePath) && File.Exists(model.SourcePath))
            {
                string srcDir = Path.GetFullPath(Path.GetDirectoryName(model.SourcePath)).TrimEnd('\\');
                string locDir = Path.GetFullPath(localComponentsDir).TrimEnd('\\');
                if (string.Equals(srcDir, locDir, StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileName(model.SourcePath);
            }

            string baseName = SanitizeFileName(
                !string.IsNullOrWhiteSpace(model.DisplayName)
                    ? model.DisplayName
                    : (!string.IsNullOrWhiteSpace(model.SourcePath) ? Path.GetFileNameWithoutExtension(model.SourcePath) : "Component"));
            string candidate = baseName + ".json";
            string targetPath = Path.Combine(localComponentsDir, candidate);

            // If file with same name exists, reuse if identical geometry; otherwise disambiguate with suffix
            string targetSig = BuildGeometrySignature("", model.Width, model.Height, model.LedCoordinates);
            int suffix = 2;
            while (File.Exists(targetPath))
            {
                var existing = LoadFromFile(targetPath);
                if (existing != null && BuildGeometrySignature("", existing.Width, existing.Height, existing.LedCoordinates) == targetSig)
                {
                    model.SourcePath = targetPath;
                    model.IsLocal = true;
                    return candidate;
                }
                candidate = baseName + "_" + suffix + ".json";
                targetPath = Path.Combine(localComponentsDir, candidate);
                suffix++;
            }

            return SaveModelJson(localComponentsDir, model, candidate);
        }

        public static string BuildGeometrySignature(string name, int w, int h, List<int[]> coords)
        {
            var sb = new StringBuilder();
            sb.Append(name ?? "").Append('|').Append(w).Append('x').Append(h).Append('|');
            if (coords != null)
            {
                sb.Append(coords.Count).Append(':');
                foreach (var pt in coords)
                    if (pt != null && pt.Length >= 2) sb.Append(pt[0]).Append(',').Append(pt[1]).Append(';');
            }
            return sb.ToString();
        }

        public static string SaveModelWithPolicy(ComponentModel model, string localComponentsDir, ModelConflictPolicy policy)
        {
            if (model == null) return "";
            if (!Directory.Exists(localComponentsDir)) Directory.CreateDirectory(localComponentsDir);

            string baseName = SanitizeFileName(
                !string.IsNullOrWhiteSpace(model.DisplayName)
                    ? model.DisplayName
                    : (!string.IsNullOrWhiteSpace(model.SourcePath) ? Path.GetFileNameWithoutExtension(model.SourcePath) : "Component"));
            string candidate = baseName + ".json";
            string targetPath = Path.Combine(localComponentsDir, candidate);

            if (!File.Exists(targetPath) || policy == ModelConflictPolicy.OverwriteExisting)
                return SaveModelJson(localComponentsDir, model, candidate);

            if (policy == ModelConflictPolicy.KeepExistingFile)
            {
                model.SourcePath = targetPath;
                model.IsLocal = true;
                return candidate;
            }

            if (policy == ModelConflictPolicy.SaveAsNewFile)
            {
                int suffix = 2;
                while (File.Exists(targetPath))
                {
                    candidate = baseName + "_" + suffix + ".json";
                    targetPath = Path.Combine(localComponentsDir, candidate);
                    suffix++;
                }
                return SaveModelJson(localComponentsDir, model, candidate);
            }

            return EnsureModelInLocalComponents(model, localComponentsDir);
        }

        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Component";
            string s = name.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
                s = s.Replace(invalid, '_');
            s = s.Trim(' ', '.');
            return string.IsNullOrEmpty(s) ? "Component" : s;
        }

        static string StripBase64ImageField(string json)
        {
            int idx = json.IndexOf("\"Image\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return json;
            int colon = json.IndexOf(':', idx + 7);
            if (colon < 0) return json;
            int q1 = json.IndexOf('"', colon + 1);
            if (q1 < 0) return json;
            int q2 = q1 + 1;
            while (q2 < json.Length)
            {
                if (json[q2] == '"' && json[q2 - 1] != '\\') break;
                q2++;
            }
            if (q2 >= json.Length) return json;
            return json.Substring(0, q1 + 1) + json.Substring(q2);
        }

        public static ComponentModel CreateCustom(string name, string shape, int ledCount, int matrixCols = 8, int matrixRows = 4)
        {
            ledCount = Math.Max(1, Math.Min(132, ledCount));
            var coords = new List<int[]>();
            int w = 1, h = 1;

            if (shape == "strip")
            {
                w = ledCount;
                h = 1;
                for (int i = 0; i < ledCount; i++) coords.Add(new int[] { i, 0 });
            }
            else if (shape == "ring")
            {
                int size = ledCount <= 12 ? 11 : (ledCount <= 24 ? 17 : 25);
                w = size; h = size;
                double cx = (size - 1) / 2.0;
                double cy = (size - 1) / 2.0;
                double r = (size - 3) / 2.0;
                for (int i = 0; i < ledCount; i++)
                {
                    double ang = -Math.PI / 2.0 + (2.0 * Math.PI * i) / ledCount;
                    int lx = (int)Math.Round(cx + r * Math.Cos(ang));
                    int ly = (int)Math.Round(cy + r * Math.Sin(ang));
                    coords.Add(new int[] { Math.Max(0, Math.Min(w - 1, lx)), Math.Max(0, Math.Min(h - 1, ly)) });
                }
            }
            else if (shape == "square")
            {
                int side = Math.Max(2, (int)Math.Ceiling(ledCount / 4.0) + 1);
                w = side; h = side;
                int perim = (side - 1) * 4;
                for (int i = 0; i < ledCount; i++)
                {
                    double pos = (perim * (double)i) / ledCount;
                    int seg = (int)(pos / (side - 1)) % 4;
                    int step = (int)Math.Round(pos - seg * (side - 1));
                    step = Math.Max(0, Math.Min(side - 1, step));
                    int lx = 0, ly = 0;
                    if (seg == 0) { lx = step; ly = 0; }
                    else if (seg == 1) { lx = side - 1; ly = step; }
                    else if (seg == 2) { lx = (side - 1) - step; ly = side - 1; }
                    else { lx = 0; ly = (side - 1) - step; }
                    coords.Add(new int[] { lx, ly });
                }
            }
            else // matrix
            {
                w = Math.Max(1, Math.Min(32, matrixCols));
                h = Math.Max(1, Math.Min(32, matrixRows));
                ledCount = Math.Min(132, w * h);
                for (int y = 0; y < h && coords.Count < ledCount; y++)
                    for (int x = 0; x < w && coords.Count < ledCount; x++)
                        coords.Add(new int[] { x, y });
            }

            return new ComponentModel
            {
                DisplayName = string.IsNullOrWhiteSpace(name) ? ("自定义 " + ledCount + " LED") : name.Trim(),
                Brand = "自定义",
                Category = shape,
                Width = w,
                Height = h,
                LedCount = coords.Count,
                LedCoordinates = coords
            };
        }
    }

    internal static class JsonPrettyPrint
    {
        public static string Format(string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            var sb = new StringBuilder(json.Length + 256);
            int indent = 0;
            bool inString = false;
            bool escaped = false;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inString)
                {
                    sb.Append(ch);
                    if (escaped) escaped = false;
                    else if (ch == '\\') escaped = true;
                    else if (ch == '"') inString = false;
                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inString = true;
                        sb.Append(ch);
                        break;
                    case '{':
                    case '[':
                        sb.Append(ch);
                        // Keep small coordinate arrays [1,2] compact on one line
                        if (ch == '[' && i + 1 < json.Length && json[i + 1] != '{' && json[i + 1] != '[')
                        {
                            int close = json.IndexOf(']', i + 1);
                            if (close > i && close - i < 24 && json.IndexOf('{', i, close - i) < 0)
                            {
                                sb.Append(json.Substring(i + 1, close - i));
                                i = close;
                                break;
                            }
                        }
                        indent++;
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                        break;
                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(ch)) sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
