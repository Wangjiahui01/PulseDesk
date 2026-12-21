using System.Runtime.InteropServices;
using System.Text;
using PulseDesk.Models;

namespace PulseDesk.Services;

public sealed class NvidiaProvider : IDisposable
{
    private const int NvmlSuccess = 0;
    private const int NvmlTemperatureGpu = 0;
    private const int NvmlClockGraphics = 0;
    private const int NvmlClockMemory = 2;
    private const int NvmlFanSpeedPercent = 0;

    private IntPtr _device;
    private bool _initialized;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCount_v2(out uint count);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int nvmlSystemGetDriverVersion(StringBuilder version, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temperature);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo memory);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetFanSpeed_v2(IntPtr device, uint fan, out uint percent);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint clockMhz);

    private bool Initialize()
    {
        if (_disposed)
            return false;
        if (_initialized)
            return _device != IntPtr.Zero;
        _initialized = true;
        try
        {
            if (nvmlInit_v2() != NvmlSuccess)
                return false;
            if (nvmlDeviceGetCount_v2(out var count) != NvmlSuccess || count == 0)
                return false;
            if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != NvmlSuccess)
            {
                _device = IntPtr.Zero;
                return false;
            }
            return true;
        }
        catch
        {
            _device = IntPtr.Zero;
            return false;
        }
    }

    public NvidiaMetrics? GetMetrics()
    {
        if (!Initialize() || _device == IntPtr.Zero)
            return null;

        try
        {
            var name = new StringBuilder(128);
            if (nvmlDeviceGetName(_device, name, (uint)name.Capacity) != NvmlSuccess)
                name.Append("NVIDIA GPU");

            var driver = new StringBuilder(64);
            if (nvmlSystemGetDriverVersion(driver, (uint)driver.Capacity) != NvmlSuccess)
                driver.Append(string.Empty);

            double? load = null;
            if (nvmlDeviceGetUtilizationRates(_device, out var utilization) == NvmlSuccess)
                load = utilization.Gpu;

            double? temperature = null;
            if (nvmlDeviceGetTemperature(_device, NvmlTemperatureGpu, out var temp) == NvmlSuccess)
                temperature = temp;

            double? memoryUsed = null;
            double? memoryTotal = null;
            if (nvmlDeviceGetMemoryInfo(_device, out var memory) == NvmlSuccess)
            {
                memoryUsed = memory.Used / 1024d / 1024d;
                memoryTotal = memory.Total / 1024d / 1024d;
            }

            double? power = null;
            if (nvmlDeviceGetPowerUsage(_device, out var milliwatts) == NvmlSuccess)
                power = milliwatts / 1000d;

            double? powerLimit = null;
            if (nvmlDeviceGetPowerManagementLimit(_device, out var limitMilliwatts) == NvmlSuccess)
                powerLimit = limitMilliwatts / 1000d;

            double? fanPercent = null;
            if (nvmlDeviceGetFanSpeed(_device, out var fan) == NvmlSuccess)
                fanPercent = fan;
            else if (nvmlDeviceGetFanSpeed_v2(_device, NvmlFanSpeedPercent, out fan) == NvmlSuccess)
                fanPercent = fan;

            double? coreClock = null;
            if (nvmlDeviceGetClockInfo(_device, NvmlClockGraphics, out var graphicsClock) == NvmlSuccess)
                coreClock = graphicsClock;

            double? memoryClock = null;
            if (nvmlDeviceGetClockInfo(_device, NvmlClockMemory, out var memoryClockMhz) == NvmlSuccess)
                memoryClock = memoryClockMhz;

            return new NvidiaMetrics
            {
                Name = name.ToString().Trim(),
                DriverVersion = driver.ToString().Trim(),
                Load = load,
                Temperature = temperature,
                MemoryUsedMb = memoryUsed,
                MemoryTotalMb = memoryTotal,
                PowerWatts = power,
                PowerLimitWatts = powerLimit,
                FanPercent = fanPercent,
                CoreClockMhz = coreClock,
                MemoryClockMhz = memoryClock
            };
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_device != IntPtr.Zero)
        {
            try
            {
                nvmlShutdown();
            }
            catch
            {
                // Driver may already be unloading.
            }
            _device = IntPtr.Zero;
        }
    }
}
