using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace RgbLite
{
    public sealed class EffectPreset
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string EffectKey { get; set; }
        public string EffectName { get; set; }
        public string SolidColorHex { get; set; }
        public int BrightnessPct { get; set; }
        public int RenderFps { get; set; }
        public int TargetFps { get; set; }
        public string LayoutPresetId { get; set; }
        public string LayoutPresetName { get; set; }
        public Dictionary<string, string> Params { get; set; }

        public EffectPreset()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            SolidColorHex = "#00B8FF";
            BrightnessPct = 100;
            RenderFps = 30;
            TargetFps = 30;
            LayoutPresetId = "";
            LayoutPresetName = "";
            Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            if (!string.IsNullOrWhiteSpace(LayoutPresetName))
                return string.Format("{0}  ({1} · 布局:{2})", Name, EffectName, LayoutPresetName);
            return string.Format("{0}  ({1})", Name, EffectName);
        }
    }

    public sealed class LayoutPreset
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<LayoutItemDto> Items { get; set; }

        public LayoutPreset()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            Name = "默认布局";
            Items = new List<LayoutItemDto>();
        }

        public override string ToString()
        {
            return Name ?? "未命名布局";
        }
    }

    public sealed class LayoutPresetStore
    {
        public List<LayoutPreset> Items { get; set; }

        public LayoutPresetStore()
        {
            Items = new List<LayoutPreset>();
        }

        public static LayoutPresetStore Load(string path)
        {
            var store = new LayoutPresetStore();
            if (!File.Exists(path)) return store;
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var loaded = js.Deserialize<LayoutPresetStore>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded != null && loaded.Items != null)
                {
                    foreach (var lp in loaded.Items)
                    {
                        if (lp.Items == null) lp.Items = new List<LayoutItemDto>();
                        if (string.IsNullOrWhiteSpace(lp.Id)) lp.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
                        if (string.IsNullOrWhiteSpace(lp.Name)) lp.Name = "未命名布局";
                    }
                    return loaded;
                }
            }
            catch { }
            return store;
        }

        public void Save(string path)
        {
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(path, JsonPrettyPrint.Format(js.Serialize(this)), Encoding.UTF8);
            }
            catch { }
        }

        public LayoutPreset FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            foreach (var p in Items)
                if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        public LayoutPreset FindByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string trimmed = name.Trim();
            foreach (var p in Items)
                if (string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }
    }

    public sealed class RgbAppSettings
    {
        public string EffectsFolder { get; set; }
        public string ComponentsFolder { get; set; }
        public string LastEffectKey { get; set; }
        public string LastEffectName { get; set; }
        public string LastPresetId { get; set; }
        public string ActiveLayoutPresetId { get; set; }
        public int BrightnessPct { get; set; }
        public int RenderFps { get; set; }
        public int TargetFps { get; set; }
        public bool ShowOverlay { get; set; }
        public bool RamSyncEnabled { get; set; }
        public bool RamExitSolidEnabled { get; set; }
        public string RamExitSolidHex { get; set; }
        public bool RamKeepLitOnSleep { get; set; }
        public bool GpuExitSolidEnabled { get; set; }
        public string GpuExitSolidHex { get; set; }
        public string SolidColorHex { get; set; }
        public bool SilentStart { get; set; }
        public Dictionary<string, Dictionary<string, string>> EffectParamsCache { get; set; }

        public static string DefaultEffectsFolder
        {
            get
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Effects").TrimEnd('\\', '/');
            }
        }

        public static string ResolveEffectsFolder(string configured)
        {
            if (string.IsNullOrWhiteSpace(configured))
                return DefaultEffectsFolder;
            string trimmed = configured.Trim();
            if (!Path.IsPathRooted(trimmed))
                return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, trimmed)).TrimEnd('\\', '/');
            return trimmed.TrimEnd('\\', '/');
        }

        public static string ToStoredEffectsFolder(string fullPath)
        {
            string resolved = ResolveEffectsFolder(fullPath);
            if (string.Equals(resolved, DefaultEffectsFolder, StringComparison.OrdinalIgnoreCase))
                return "Effects";
            return resolved;
        }

        public static string DefaultComponentsFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    @"WhirlwindFX\Components");
            }
        }

        public RgbAppSettings()
        {
            EffectsFolder = "Effects";
            ComponentsFolder = DefaultComponentsFolder;
            BrightnessPct = 100;
            RenderFps = 30;
            TargetFps = 30;
            ShowOverlay = true;
            RamSyncEnabled = true;
            RamExitSolidEnabled = false;
            RamExitSolidHex = "#FF1800";
            RamKeepLitOnSleep = false;
            GpuExitSolidEnabled = false;
            GpuExitSolidHex = "#FF1800";
            SolidColorHex = "#00B8FF";
            SilentStart = false;
            EffectParamsCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        }

        public static RgbAppSettings Load(string path)
        {
            var cfg = new RgbAppSettings();
            if (!File.Exists(path)) return cfg;
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var loaded = js.Deserialize<RgbAppSettings>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded != null)
                {
                    cfg = loaded;
                    if (string.IsNullOrWhiteSpace(cfg.EffectsFolder))
                        cfg.EffectsFolder = "Effects";
                    if (string.IsNullOrWhiteSpace(cfg.ComponentsFolder))
                        cfg.ComponentsFolder = DefaultComponentsFolder;
                    if (cfg.BrightnessPct < 0 || cfg.BrightnessPct > 100) cfg.BrightnessPct = 100;
                    if (cfg.RenderFps != 15 && cfg.RenderFps != 30 && cfg.RenderFps != 60) cfg.RenderFps = 30;
                    if (cfg.TargetFps != 15 && cfg.TargetFps != 30 && cfg.TargetFps != 60) cfg.TargetFps = 30;
                    if (string.IsNullOrWhiteSpace(cfg.SolidColorHex)) cfg.SolidColorHex = "#00B8FF";
                    if (string.IsNullOrWhiteSpace(cfg.RamExitSolidHex)) cfg.RamExitSolidHex = "#FF1800";
                    if (string.IsNullOrWhiteSpace(cfg.GpuExitSolidHex)) cfg.GpuExitSolidHex = "#FF1800";
                    if (cfg.EffectParamsCache == null)
                        cfg.EffectParamsCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { }
            return cfg;
        }

        public void Save(string path)
        {
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(path, JsonPrettyPrint.Format(js.Serialize(this)), Encoding.UTF8);
            }
            catch { }
        }
    }

    public sealed class PresetStore
    {
        public List<EffectPreset> Items { get; set; }

        public PresetStore()
        {
            Items = new List<EffectPreset>();
        }

        public static PresetStore Load(string path)
        {
            var store = new PresetStore();
            if (!File.Exists(path)) return store;
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var loaded = js.Deserialize<PresetStore>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded != null && loaded.Items != null)
                {
                    foreach (var p in loaded.Items)
                    {
                        if (p.Params == null) p.Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    }
                    return loaded;
                }
            }
            catch { }
            return store;
        }

        public void Save(string path)
        {
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                File.WriteAllText(path, JsonPrettyPrint.Format(js.Serialize(this)), Encoding.UTF8);
            }
            catch { }
        }

        public EffectPreset FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var p in Items)
                if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        public EffectPreset FindByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach (var p in Items)
                if (string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }
    }

    public static class RgbAutoStartManager
    {
        const string TaskName = "RgbLite";

        public static bool IsEnabled()
        {
            return RunSchtasks("/Query /TN \"" + TaskName + "\"") == 0;
        }

        public static bool SetEnabled(bool enable, string exePath, bool silentStart, out string error)
        {
            error = null;
            if (!enable)
            {
                int delCode = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
                if (delCode != 0 && IsEnabled())
                {
                    error = "移除开机自启动计划任务失败";
                    return false;
                }
                return true;
            }

            string workDir = Path.GetDirectoryName(exePath) ?? "";
            string argsXml = silentStart ? "<Arguments>--silent</Arguments>" : "";
            string xml = string.Format(
@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{0}</Command>
      {1}
      <WorkingDirectory>{2}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>",
                EscapeXml(exePath),
                argsXml,
                EscapeXml(workDir));

            string tmpXml = Path.Combine(Path.GetTempPath(), "RgbLite_Task.xml");
            try
            {
                File.WriteAllText(tmpXml, xml, Encoding.Unicode);
                int code = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmpXml + "\" /F");
                if (code != 0)
                {
                    error = "创建开机自启动计划任务失败 (错误码 " + code + ")";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { }
            }
        }

        static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        static int RunSchtasks(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit(4000);
                    return p.ExitCode;
                }
            }
            catch
            {
                return -1;
            }
        }
    }
}
