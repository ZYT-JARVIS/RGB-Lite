using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.CSharp;

namespace RgbLite
{
    /// <summary>
    /// Unified hardware driver contract for all Plugins\*.cs RGB devices.
    /// RgbLite.exe itself contains zero hardcoded hardware drivers.
    /// </summary>
    public interface IRgbDevice : IDisposable
    {
        string DeviceKey { get; }
        string DisplayName { get; }
        string Kind { get; }
        bool IsConnected { get; }
        string StatusText { get; }
        void Initialize(string baseDir);
        bool EnsureConnected();
        void SendFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById);
        void TurnOff(ChassisLayout layout);
        void OnSuspend();
        void OnResume();
    }

    /// <summary>
    /// Descriptor for a hardware onboard / boot-default lighting mode declared by a plugin.
    /// </summary>
    public sealed class OnboardModeOption
    {
        public int ModeId { get; set; }
        public string Name { get; set; }
        public bool SupportsColor { get; set; }
        public bool SupportsSpeed { get; set; }
        public bool SupportsDirection { get; set; }
    }

    /// <summary>
    /// Descriptor for an independently addressable onboard lighting target (e.g. a single RAM stick or all sticks).
    /// </summary>
    public sealed class OnboardTargetOption
    {
        public string TargetId { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// Optional capability interface for Plugins\*.cs devices supporting onboard / boot-default lighting.
    /// </summary>
    public interface IOnboardLightingDevice
    {
        string OnboardTitle { get; }
        string OnboardNote { get; }
        bool IsOnboardPreviewActive { get; }
        OnboardTargetOption[] OnboardTargets { get; }
        OnboardModeOption[] SupportedOnboardModes { get; }
        bool ApplyOnboardEffect(string targetId, int modeId, byte r, byte g, byte b, byte speed, byte direction, bool saveToFlash, out string statusMessage);
        bool RestoreDirectMode(out string statusMessage);
    }

    /// <summary>
    /// Optional capability interface for fixed-geometry external plugins (e.g. keyboards, mice, pads)
    /// that bundle their LED layout directly inside the .cs plugin (just like SignalRGB device .js files).
    /// </summary>
    public interface IFixedGeometryDevice
    {
        LedComponent CreateDefaultComponent();
        void ApplyGeometry(LedComponent existing);
    }

    /// <summary>
    /// Optional capability interface for plugins that want custom RAM-only exit solid color handling
    /// (preventing Dispose() from overwriting the final solid color with factory onboard mode).
    /// </summary>
    public interface IExitSolidColorDevice
    {
        bool ApplyExitSolidColor(byte r, byte g, byte b);
    }

    public sealed class DeviceManager : IDisposable
    {
        readonly object _lock = new object();
        readonly List<IRgbDevice> _devices = new List<IRgbDevice>();
        readonly List<string> _pluginNotes = new List<string>();

        public List<IRgbDevice> Devices { get { lock (_lock) { return new List<IRgbDevice>(_devices); } } }
        public List<string> PluginNotes { get { lock (_lock) { return new List<string>(_pluginNotes); } } }
        public int LoadedCount { get { lock (_lock) { return _devices.Count; } } }

        /// <summary>
        /// Hot-compiles and loads all Plugins\*.cs files implementing IRgbDevice (zero extra DLLs / ~0 MB overhead).
        /// </summary>
        public void LoadPlugins(string pluginsDir, string baseDir)
        {
            lock (_lock)
            {
                foreach (var d in _devices)
                {
                    try { d.Dispose(); } catch { }
                }
                _devices.Clear();
                _pluginNotes.Clear();

                if (string.IsNullOrEmpty(pluginsDir) || !Directory.Exists(pluginsDir))
                {
                    _pluginNotes.Add("未找到 Plugins 目录，当前未加载任何硬件驱动插件。");
                    return;
                }

                string[] files;
                try { files = Directory.GetFiles(pluginsDir, "*.cs", SearchOption.TopDirectoryOnly); }
                catch { return; }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                if (files.Length == 0)
                {
                    _pluginNotes.Add("Plugins 目录为空，请放入 *.cs 设备驱动插件。");
                    return;
                }

                string selfAsm = Assembly.GetExecutingAssembly().Location;
                using (var provider = new CSharpCodeProvider())
                {
                    foreach (string file in files)
                    {
                        string fileName = Path.GetFileName(file);
                        try
                        {
                            var cp = new CompilerParameters
                            {
                                GenerateInMemory = true,
                                GenerateExecutable = false,
                                TreatWarningsAsErrors = false
                            };
                            cp.ReferencedAssemblies.Add("System.dll");
                            cp.ReferencedAssemblies.Add("System.Core.dll");
                            cp.ReferencedAssemblies.Add("System.Web.Extensions.dll");
                            if (!string.IsNullOrEmpty(selfAsm) && File.Exists(selfAsm))
                                cp.ReferencedAssemblies.Add(selfAsm);

                            string source = File.ReadAllText(file);
                            CompilerResults res = provider.CompileAssemblyFromSource(cp, source);
                            if (res.Errors.HasErrors)
                            {
                                string firstErr = res.Errors[0].ErrorText;
                                _pluginNotes.Add(string.Format("[失败] {0}: {1}", fileName, firstErr));
                                continue;
                            }

                            int loadedCount = 0;
                            foreach (Type t in res.CompiledAssembly.GetTypes())
                            {
                                if (t.IsAbstract || t.IsInterface) continue;
                                if (!typeof(IRgbDevice).IsAssignableFrom(t)) continue;
                                var dev = Activator.CreateInstance(t) as IRgbDevice;
                                if (dev != null)
                                {
                                    dev.Initialize(baseDir);
                                    dev.EnsureConnected();
                                    _devices.Add(dev);
                                    loadedCount++;
                                    _pluginNotes.Add(string.Format("[已加载] {0} · {1} ({2})", fileName, dev.DisplayName, dev.StatusText));
                                }
                            }
                            if (loadedCount == 0)
                                _pluginNotes.Add(string.Format("[忽略] {0}: 未发现 IRgbDevice 实现类", fileName));
                        }
                        catch (Exception ex)
                        {
                            _pluginNotes.Add(string.Format("[异常] {0}: {1}", fileName, ex.Message));
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Hydrates fixed-geometry plugin components (e.g. keyboards) from their .cs plugins
        /// and auto-registers connected fixed-geometry devices that are not yet in the layout.
        /// </summary>
        public bool SyncFixedGeometryComponents(ChassisLayout layout)
        {
            if (layout == null) return false;
            bool modified = false;
            IRgbDevice[] snapshot;
            lock (_lock) { snapshot = _devices.ToArray(); }

            foreach (var dev in snapshot)
            {
                var fixedDev = dev as IFixedGeometryDevice;
                if (fixedDev == null) continue;

                bool found = false;
                foreach (var comp in layout.Components)
                {
                    if (string.Equals(comp.Kind, dev.Kind, StringComparison.OrdinalIgnoreCase))
                    {
                        fixedDev.ApplyGeometry(comp);
                        comp.ModelMissing = false;
                        found = true;
                    }
                }

                if (!found && dev.IsConnected)
                {
                    var defComp = fixedDev.CreateDefaultComponent();
                    if (defComp != null)
                    {
                        layout.Components.Add(defComp);
                        modified = true;
                    }
                }
            }
            return modified;
        }

        public void DispatchFrame(ChassisLayout layout, Dictionary<string, byte[]> componentRgbById, bool ramSyncEnabled)
        {
            IRgbDevice[] snapshot;
            lock (_lock) { snapshot = _devices.ToArray(); }

            foreach (var dev in snapshot)
            {
                if (dev.Kind == "ram" && !ramSyncEnabled) continue;
                try { dev.SendFrame(layout, componentRgbById); }
                catch { }
            }
        }

        public void TurnOffAll(ChassisLayout layout)
        {
            IRgbDevice[] snapshot;
            lock (_lock) { snapshot = _devices.ToArray(); }

            foreach (var dev in snapshot)
            {
                try { dev.TurnOff(layout); }
                catch { }
            }
        }

        public void SetKindSolidColor(ChassisLayout layout, string kind, byte r, byte g, byte b)
        {
            if (layout == null || string.IsNullOrEmpty(kind)) return;
            IRgbDevice[] snapshot;
            lock (_lock) { snapshot = _devices.ToArray(); }

            var solidMap = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in layout.Components)
            {
                if (!string.Equals(c.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
                byte[] buf = new byte[Math.Max(0, c.LedCount) * 3];
                for (int i = 0; i < c.LedCount; i++)
                {
                    buf[i * 3] = r;
                    buf[i * 3 + 1] = g;
                    buf[i * 3 + 2] = b;
                }
                solidMap[c.Id] = buf;
            }
            if (solidMap.Count == 0) return;

            // Ensure any per-device FPS throttle (e.g. ENE RAM 65ms SMBus throttle) will not drop this final solid frame
            System.Threading.Thread.Sleep(75);

            foreach (var dev in snapshot)
            {
                if (!string.Equals(dev.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var exitDev = dev as IExitSolidColorDevice;
                    if (exitDev != null)
                    {
                        exitDev.ApplyExitSolidColor(r, g, b);
                        continue;
                    }
                    var ob = dev as IOnboardLightingDevice;
                    if (ob != null && ob.IsOnboardPreviewActive)
                    {
                        string ignored;
                        ob.RestoreDirectMode(out ignored);
                    }
                    dev.SendFrame(layout, solidMap);
                }
                catch { }
            }
        }

        public void OnSuspend(ChassisLayout layout, bool keepRamLit = false, bool ramSolidOnSleep = false, byte ramR = 0, byte ramG = 0, byte ramB = 0)
        {
            IRgbDevice[] snapshot;
            lock (_lock) { snapshot = _devices.ToArray(); }

            foreach (var dev in snapshot)
            {
                try
                {
                    if (string.Equals(dev.Kind, "ram", StringComparison.OrdinalIgnoreCase) && keepRamLit)
                    {
                        if (ramSolidOnSleep)
                            SetKindSolidColor(layout, "ram", ramR, ramG, ramB);
                        dev.OnSuspend();
                    }
                    else
                    {
                        dev.TurnOff(layout);
                        dev.OnSuspend();
                    }
                }
                catch { }
            }
        }

        public void OnResume()
        {
            IRgbDevice[] snapshot;
            lock (_lock) { snapshot = _devices.ToArray(); }

            foreach (var dev in snapshot)
            {
                try { dev.OnResume(); }
                catch { }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                foreach (var d in _devices)
                {
                    try { d.Dispose(); } catch { }
                }
                _devices.Clear();
            }
        }
    }
}
