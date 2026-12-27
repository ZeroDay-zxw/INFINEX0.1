using Infinex.Models;
using LibreHardwareMonitor.Hardware;

namespace Infinex.Services;

/// <summary>
/// Hardware monitoring engine built on LibreHardwareMonitorLib.
/// - First launch (or explicit manual rescan): performs one full hardware discovery scan.
/// - Normal operation & subsequent launches: NEVER performs a full scan; only enables
///   and polls the exact hardware nodes owning sensors checked for active display mode(s).
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly object _syncLock = new();
    private Computer? _computer;
    private readonly List<IHardware> _activeHardwareNodes = new();
    private readonly List<(SensorItem Item, ISensor Sensor)> _activeBindings = new();
    private bool _disposed;

    public int ActiveHardwareNodeCount
    {
        get { lock (_syncLock) return _activeHardwareNodes.Count; }
    }

    public int ActiveSensorCount
    {
        get { lock (_syncLock) return _activeBindings.Count; }
    }

    /// <summary>
    /// Performs a one-time full discovery of all hardware sensors exposed by Windows.
    /// Merges with any existing saved sensor selections/custom names.
    /// </summary>
    public Task<List<SensorItem>> PerformFullDiscoveryAsync(List<SensorItem>? existingCatalog = null)
    {
        return Task.Run(() =>
        {
            var previousMap = (existingCatalog ?? new List<SensorItem>())
                .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var isFirstEverDiscovery = previousMap.Count == 0;
            var hasExistingTaskbarSelections = previousMap.Values.Any(s => s.IsSelectedInTaskbar);
            var discovered = new List<SensorItem>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var discoveryComputer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsStorageEnabled = true,
                IsBatteryEnabled = true,
                IsNetworkEnabled = true,
                IsPsuEnabled = true
            };

            try
            {
                discoveryComputer.Open();

                UpdateHardwareTree(discoveryComputer.Hardware);
                Thread.Sleep(180);
                UpdateHardwareTree(discoveryComputer.Hardware);

                int order = 0;
                foreach (var hw in discoveryComputer.Hardware)
                {
                    CollectSensorsRecursive(hw, discovered, seenIds, previousMap, ref order);
                }
            }
            finally
            {
                try { discoveryComputer.Close(); } catch { }
            }

            if (isFirstEverDiscovery && discovered.Count > 0)
            {
                ApplyCuratedInitialSelections(discovered, includeFloating: true, includeTaskbar: true);
            }
            else if (discovered.Count > 0)
            {
                // If user previously scanned before PawnIO was installed, ensure CPU temp/clock
                // and taskbar starter defaults can be populated smoothly if missing.
                bool hasAnyCpuTempSelected = discovered.Any(s =>
                    s.IsSelected && s.HardwareType == nameof(HardwareType.Cpu) &&
                    s.SensorType == nameof(SensorType.Temperature));
                if (!hasAnyCpuTempSelected)
                {
                    ApplyCuratedCpuMissingSelections(discovered);
                }

                if (!hasExistingTaskbarSelections)
                {
                    ApplyCuratedInitialSelections(discovered, includeFloating: false, includeTaskbar: true);
                }
            }

            discovered.Sort((a, b) =>
            {
                var catCmp = GetCategoryPriority(a.Category).CompareTo(GetCategoryPriority(b.Category));
                return catCmp != 0 ? catCmp : a.SortOrder.CompareTo(b.SortOrder);
            });

            return discovered;
        });
    }

    /// <summary>
    /// Configures the live monitor to ONLY enable hardware groups and ONLY poll
    /// the exact sensors currently needed by the active DisplayLayoutMode.
    /// </summary>
    public Task ConfigureTargetedMonitoringAsync(IEnumerable<SensorItem> allSensors, DisplayLayoutMode layoutMode)
    {
        var selected = allSensors
            .Where(s => layoutMode switch
            {
                DisplayLayoutMode.FloatingOnly => s.IsSelected,
                DisplayLayoutMode.TaskbarOnly => s.IsSelectedInTaskbar,
                DisplayLayoutMode.Both => s.IsSelected || s.IsSelectedInTaskbar,
                _ => s.IsSelected
            })
            .OrderBy(s => s.SortOrder)
            .ToList();

        return Task.Run(() =>
        {
            lock (_syncLock)
            {
                CloseCurrentComputer();

                if (selected.Count == 0)
                    return;

                var neededTypes = selected
                    .Select(s => s.HardwareType)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var computer = new Computer
                {
                    IsCpuEnabled = neededTypes.Contains(nameof(HardwareType.Cpu)),
                    IsGpuEnabled = neededTypes.Contains(nameof(HardwareType.GpuNvidia))
                                   || neededTypes.Contains(nameof(HardwareType.GpuAmd))
                                   || neededTypes.Contains(nameof(HardwareType.GpuIntel)),
                    IsMemoryEnabled = neededTypes.Contains(nameof(HardwareType.Memory)),
                    IsMotherboardEnabled = neededTypes.Contains(nameof(HardwareType.Motherboard))
                                           || neededTypes.Contains(nameof(HardwareType.SuperIO))
                                           || neededTypes.Contains(nameof(HardwareType.EmbeddedController)),
                    IsControllerEnabled = neededTypes.Contains(nameof(HardwareType.Cooler)),
                    IsStorageEnabled = neededTypes.Contains(nameof(HardwareType.Storage)),
                    IsBatteryEnabled = neededTypes.Contains(nameof(HardwareType.Battery)),
                    IsNetworkEnabled = neededTypes.Contains(nameof(HardwareType.Network)),
                    IsPsuEnabled = neededTypes.Contains(nameof(HardwareType.Psu))
                };

                try
                {
                    computer.Open();
                    _computer = computer;

                    var selectedById = selected.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
                    var boundHardware = new HashSet<IHardware>();

                    foreach (var hw in computer.Hardware)
                    {
                        BindSelectedSensorsRecursive(hw, selectedById, boundHardware);
                    }

                    _activeHardwareNodes.AddRange(boundHardware);
                    _activeBindings.Sort((a, b) => a.Item.SortOrder.CompareTo(b.Item.SortOrder));
                }
                catch
                {
                    try { computer.Close(); } catch { }
                    _computer = null;
                    _activeHardwareNodes.Clear();
                    _activeBindings.Clear();
                }
            }
        });
    }

    public List<(SensorItem Item, float? Value)> PollSelectedSensors()
    {
        var results = new List<(SensorItem, float?)>();

        lock (_syncLock)
        {
            if (_disposed || _computer == null || _activeBindings.Count == 0)
                return results;

            for (int i = 0; i < _activeHardwareNodes.Count; i++)
            {
                try
                {
                    _activeHardwareNodes[i].Update();
                }
                catch { }
            }

            results.Capacity = _activeBindings.Count;
            for (int i = 0; i < _activeBindings.Count; i++)
            {
                var (item, sensor) = _activeBindings[i];
                results.Add((item, sensor.Value));
            }
        }

        return results;
    }

    private static void UpdateHardwareTree(IList<IHardware> hardwareList)
    {
        foreach (var hw in hardwareList)
        {
            try { hw.Update(); } catch { }
            if (hw.SubHardware.Length > 0)
            {
                UpdateHardwareTree(hw.SubHardware);
            }
        }
    }

    private void BindSelectedSensorsRecursive(
        IHardware hardware,
        Dictionary<string, SensorItem> selectedById,
        HashSet<IHardware> boundHardware)
    {
        bool matchedAny = false;
        foreach (var sensor in hardware.Sensors)
        {
            var id = sensor.Identifier.ToString();
            if (selectedById.TryGetValue(id, out var item))
            {
                _activeBindings.Add((item, sensor));
                matchedAny = true;
            }
        }

        if (matchedAny)
        {
            boundHardware.Add(hardware);
        }

        foreach (var sub in hardware.SubHardware)
        {
            BindSelectedSensorsRecursive(sub, selectedById, boundHardware);
        }
    }

    private static void CollectSensorsRecursive(
        IHardware hardware,
        List<SensorItem> discovered,
        HashSet<string> seenIds,
        Dictionary<string, SensorItem> previousMap,
        ref int order)
    {
        foreach (var sensor in hardware.Sensors)
        {
            var id = sensor.Identifier.ToString();
            if (!seenIds.Add(id))
                continue;

            var sensorTypeStr = sensor.SensorType.ToString();
            var hwTypeStr = hardware.HardwareType.ToString();
            var supportsRing = sensor.SensorType is SensorType.Load or SensorType.Control or SensorType.Level;

            var item = new SensorItem
            {
                Id = id,
                HardwareId = hardware.Identifier.ToString(),
                HardwareName = hardware.Name,
                HardwareType = hwTypeStr,
                Category = ResolveCategory(hardware.HardwareType, sensor.SensorType),
                OriginalName = sensor.Name,
                SensorType = sensorTypeStr,
                Unit = ResolveUnit(sensor.SensorType),
                SupportsRing = supportsRing,
                InitialValue = sensor.Value,
                SortOrder = order,
                TaskbarSortOrder = order
            };
            order++;

            if (previousMap.TryGetValue(id, out var prev))
            {
                item.IsSelected = prev.IsSelected;
                item.IsSelectedInTaskbar = prev.IsSelectedInTaskbar;
                item.CustomName = prev.CustomName;
                item.TaskbarCustomName = prev.TaskbarCustomName;
                item.DisplayMode = supportsRing ? prev.DisplayMode : SensorDisplayMode.Value;
                item.SortOrder = prev.SortOrder;
                item.TaskbarSortOrder = prev.TaskbarSortOrder;
            }

            item.UpdateLiveValue(sensor.Value);
            discovered.Add(item);
        }

        foreach (var sub in hardware.SubHardware)
        {
            CollectSensorsRecursive(sub, discovered, seenIds, previousMap, ref order);
        }
    }

    private static SensorItem? FindBestCpuTemp(List<SensorItem> sensors) =>
        sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Temperature) &&
            s.InitialValue is > 0 &&
            (s.OriginalName.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("Core Average", StringComparison.OrdinalIgnoreCase)))
        ?? sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Temperature) &&
            s.InitialValue is > 0);

    private static SensorItem? FindBestCpuClock(List<SensorItem> sensors) =>
        sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Clock) &&
            s.InitialValue is > 0 &&
            (s.OriginalName.Contains("P-Core #1", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("Core #1", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("Core #0", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("Cores", StringComparison.OrdinalIgnoreCase)))
        ?? sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Clock) &&
            !s.OriginalName.Contains("Bus", StringComparison.OrdinalIgnoreCase) &&
            s.InitialValue is > 0);

    private static SensorItem? FindBestCpuVoltage(List<SensorItem> sensors) =>
        sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Voltage) &&
            s.InitialValue is > 0 &&
            (s.OriginalName.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("VID", StringComparison.OrdinalIgnoreCase)))
        ?? sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Voltage) &&
            s.InitialValue is > 0)
        ?? sensors.FirstOrDefault(s =>
            s.Category == "主板" &&
            s.SensorType == nameof(SensorType.Voltage) &&
            s.OriginalName.Contains("Vcore", StringComparison.OrdinalIgnoreCase) &&
            s.InitialValue is > 0);

    private static void ApplyCuratedCpuMissingSelections(List<SensorItem> sensors)
    {
        int nextSort = sensors.Where(s => s.IsSelected).Select(s => s.SortOrder).DefaultIfEmpty(0).Max() + 1;

        void AddIfLive(SensorItem? s, string alias)
        {
            if (s == null || s.IsSelected || s.InitialValue is not > 0) return;
            s.IsSelected = true;
            s.DisplayMode = SensorDisplayMode.Value;
            if (string.IsNullOrWhiteSpace(s.CustomName)) s.CustomName = alias;
            s.SortOrder = nextSort++;
        }

        AddIfLive(FindBestCpuTemp(sensors), "CPU 温度");
        AddIfLive(FindBestCpuClock(sensors), "CPU 频率");
        AddIfLive(FindBestCpuVoltage(sensors), "CPU 电压");
    }

    private static void ApplyCuratedInitialSelections(List<SensorItem> sensors, bool includeFloating, bool includeTaskbar)
    {
        int floatSort = 0;
        int tbSort = 0;

        void PickFloating(SensorItem? s, SensorDisplayMode mode, string? alias = null)
        {
            if (!includeFloating || s == null || s.IsSelected) return;
            s.IsSelected = true;
            s.DisplayMode = s.SupportsRing ? mode : SensorDisplayMode.Value;
            if (!string.IsNullOrWhiteSpace(alias) && string.IsNullOrWhiteSpace(s.CustomName))
                s.CustomName = alias;
            s.SortOrder = floatSort++;
        }

        void PickTaskbar(SensorItem? s, string? shortAlias = null)
        {
            if (!includeTaskbar || s == null || s.IsSelectedInTaskbar) return;
            s.IsSelectedInTaskbar = true;
            if (!string.IsNullOrWhiteSpace(shortAlias) && string.IsNullOrWhiteSpace(s.TaskbarCustomName))
                s.TaskbarCustomName = shortAlias;
            s.TaskbarSortOrder = tbSort++;
        }

        var cpuLoad = sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Load) &&
            s.OriginalName.Contains("Total", StringComparison.OrdinalIgnoreCase));

        var memLoad = sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Memory) &&
            s.SensorType == nameof(SensorType.Load) &&
            !s.OriginalName.Contains("Virtual", StringComparison.OrdinalIgnoreCase));

        var gpuLoad = sensors.FirstOrDefault(s =>
            s.Category == "显卡" &&
            s.SensorType == nameof(SensorType.Load) &&
            (s.OriginalName.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
             s.OriginalName.Contains("3D", StringComparison.OrdinalIgnoreCase)));

        var cpuTemp = FindBestCpuTemp(sensors);
        var cpuClock = FindBestCpuClock(sensors);
        var cpuVoltage = FindBestCpuVoltage(sensors);

        var cpuPower = sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Cpu) &&
            s.SensorType == nameof(SensorType.Power) &&
            s.OriginalName.Contains("Package", StringComparison.OrdinalIgnoreCase) &&
            s.InitialValue is > 0);

        var gpuTemp = sensors.FirstOrDefault(s =>
                          s.Category == "显卡" &&
                          s.SensorType == nameof(SensorType.Temperature) &&
                          s.OriginalName.Contains("Core", StringComparison.OrdinalIgnoreCase))
                      ?? sensors.FirstOrDefault(s =>
                          s.Category == "显卡" &&
                          s.SensorType == nameof(SensorType.Temperature) &&
                          s.InitialValue is > 0);

        var gpuClock = sensors.FirstOrDefault(s =>
            s.Category == "显卡" &&
            s.SensorType == nameof(SensorType.Clock) &&
            s.OriginalName.Contains("Core", StringComparison.OrdinalIgnoreCase));

        var memUsed = sensors.FirstOrDefault(s =>
            s.HardwareType == nameof(HardwareType.Memory) &&
            s.SensorType == nameof(SensorType.Data) &&
            s.OriginalName.Equals("Memory Used", StringComparison.OrdinalIgnoreCase));

        // Floating window defaults
        PickFloating(cpuLoad, SensorDisplayMode.Ring, "CPU 占用");
        PickFloating(memLoad, SensorDisplayMode.Ring, "内存占用");
        PickFloating(gpuLoad, SensorDisplayMode.Ring, "显卡占用");
        PickFloating(cpuTemp, SensorDisplayMode.Value, "CPU 温度");
        PickFloating(cpuClock, SensorDisplayMode.Value, "CPU 频率");
        PickFloating(cpuVoltage, SensorDisplayMode.Value, "CPU 电压");
        PickFloating(cpuPower, SensorDisplayMode.Value, "CPU 功耗");
        PickFloating(gpuTemp, SensorDisplayMode.Value, "显卡温度");
        PickFloating(gpuClock, SensorDisplayMode.Value, "显卡频率");
        PickFloating(memUsed, SensorDisplayMode.Value, "已用内存");

        var activeFans = sensors
            .Where(s => s.SensorType == nameof(SensorType.Fan) && s.InitialValue is > 0)
            .Take(2)
            .ToList();
        foreach (var fan in activeFans)
            PickFloating(fan, SensorDisplayMode.Value);

        // Taskbar compact mode defaults (ultra clean 4 metrics)
        PickTaskbar(cpuTemp, "CPU");
        PickTaskbar(cpuLoad, "CPU");
        PickTaskbar(gpuTemp, "GPU");
        PickTaskbar(memLoad, "内存");
    }

    private static string ResolveCategory(HardwareType hardwareType, SensorType sensorType)
    {
        if (sensorType == SensorType.Fan || hardwareType == HardwareType.Cooler)
            return "风扇";

        return hardwareType switch
        {
            HardwareType.Cpu => "CPU",
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "显卡",
            HardwareType.Memory => "内存",
            HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => "主板",
            HardwareType.Storage => "存储",
            HardwareType.Battery or HardwareType.Psu => "电源",
            HardwareType.Network => "网络",
            _ => "其他"
        };
    }

    private static int GetCategoryPriority(string category) => category switch
    {
        "CPU" => 0,
        "显卡" => 1,
        "内存" => 2,
        "风扇" => 3,
        "主板" => 4,
        "存储" => 5,
        "电源" => 6,
        "网络" => 7,
        _ => 8
    };

    private static string ResolveUnit(SensorType type) => type switch
    {
        SensorType.Temperature => "°C",
        SensorType.Load or SensorType.Control or SensorType.Level => "%",
        SensorType.Clock => "MHz",
        SensorType.Voltage => "V",
        SensorType.Power => "W",
        SensorType.Fan => "RPM",
        SensorType.Data => "GB",
        SensorType.SmallData => "MB",
        SensorType.Throughput => "B/s",
        SensorType.Current => "A",
        SensorType.Frequency => "Hz",
        SensorType.Flow => "L/h",
        _ => string.Empty
    };

    private void CloseCurrentComputer()
    {
        _activeBindings.Clear();
        _activeHardwareNodes.Clear();
        if (_computer != null)
        {
            try { _computer.Close(); } catch { }
            _computer = null;
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;
            CloseCurrentComputer();
        }
    }
}
