using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using PulseDesk.Models;

namespace PulseDesk.Services;

public static class DiagnosticsService
{
    public static string BuildHtml(
        MetricSnapshot? snapshot,
        bool elevated,
        bool pawnIoInstalled,
        bool embeddedInstallerHashOk,
        string appVersion)
    {
        var now = DateTime.Now;
        var conclusions = BuildConclusions(snapshot, elevated, pawnIoInstalled);
        var builder = new StringBuilder(12000);
        builder.AppendLine("<!doctype html>");
        builder.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        builder.AppendLine("<title>PulseDesk 诊断报告</title>");
        builder.AppendLine("<style>");
        builder.AppendLine("body{margin:0;background:#f4f6f9;color:#1f2937;font-family:\"Microsoft YaHei\",\"SimHei\",\"SimSun\";font-size:14px;line-height:1.65}");
        builder.AppendLine(".page{max-width:980px;margin:28px auto;padding:0 20px 36px}");
        builder.AppendLine("h1{margin:0 0 6px;color:#0848AF;font-size:26px}");
        builder.AppendLine("h2{margin:26px 0 10px;padding-left:10px;border-left:4px solid #0848AF;color:#0f2d5c;font-size:18px}");
        builder.AppendLine(".meta{color:#6b7280;font-size:13px;margin-bottom:18px}");
        builder.AppendLine(".card{background:#fff;border:1px solid #d9e1ec;border-radius:10px;padding:16px 18px;margin:12px 0}");
        builder.AppendLine(".grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px 22px}");
        builder.AppendLine(".kv{display:flex;justify-content:space-between;gap:14px;border-bottom:1px dashed #e5e7eb;padding:5px 0}");
        builder.AppendLine(".kv span:first-child{color:#6b7280}.kv span:last-child{text-align:right;font-weight:600}");
        builder.AppendLine(".note{padding:9px 12px;border-radius:7px;margin:7px 0;background:#eef4fb;border-left:4px solid #0848AF}");
        builder.AppendLine(".warn{background:#fff7ed;border-left-color:#c2410c}");
        builder.AppendLine("table{width:100%;border-collapse:collapse;background:#fff;border:1px solid #d9e1ec;border-radius:8px;overflow:hidden}");
        builder.AppendLine("th,td{padding:8px 10px;border-bottom:1px solid #e5e7eb;text-align:left;font-size:13px}");
        builder.AppendLine("th{background:#eaf1fb;color:#0f2d5c}tr:last-child td{border-bottom:none}");
        builder.AppendLine(".status-ok{color:#0b7a53}.status-warn{color:#b45309}.muted{color:#6b7280;font-size:12px}");
        builder.AppendLine("@media(max-width:700px){.grid{grid-template-columns:1fr}}");
        builder.AppendLine("</style></head><body><div class=\"page\">");
        builder.AppendLine("<h1>PulseDesk 传感器诊断报告</h1>");
        builder.AppendLine($"<div class=\"meta\">生成时间：{Escape(now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))} · 程序版本：{Escape(appVersion)} · 仅本机生成</div>");

        builder.AppendLine("<h2>环境与权限</h2><div class=\"card\"><div class=\"grid\">");
        AppendKeyValue(builder, "管理员权限", elevated ? "已启用" : "未启用");
        AppendKeyValue(builder, "PawnIO 驱动", pawnIoInstalled ? "已安装" : "未检测到");
        AppendKeyValue(builder, $"内置 PawnIO {PawnIoService.Version} 安装包", embeddedInstallerHashOk ? "SHA-256 校验通过" : "校验失败");
        AppendKeyValue(builder, "操作系统", snapshot?.OsName ?? RuntimeInformation.OSDescription);
        AppendKeyValue(builder, "进程架构", RuntimeInformation.ProcessArchitecture.ToString());
        AppendKeyValue(builder, "主板", snapshot?.MotherboardName ?? "--");
        AppendKeyValue(builder, "BIOS", string.IsNullOrWhiteSpace(snapshot?.BiosVersion) ? "--" : snapshot!.BiosVersion);
        AppendKeyValue(builder, "处理器", snapshot?.CpuName ?? "--");
        AppendKeyValue(builder, "显卡", snapshot?.GpuName ?? "--");
        builder.AppendLine("</div></div>");

        builder.AppendLine("<h2>诊断结论</h2>");
        if (conclusions.Count == 0)
            builder.AppendLine("<div class=\"note status-ok\">未发现会阻止传感器读取的问题。</div>");
        else
        {
            foreach (var conclusion in conclusions)
                builder.AppendLine($"<div class=\"note {(conclusion.Warning ? "warn" : string.Empty)}\">{Escape(conclusion.Text)}</div>");
        }

        if (snapshot != null)
        {
            builder.AppendLine("<h2>当前关键读数</h2><div class=\"card\"><div class=\"grid\">");
            AppendKeyValue(builder, "CPU 负载", $"{snapshot.CpuLoad:0.#}%");
            AppendKeyValue(builder, "CPU 封装温度", Format(snapshot.CpuTemperature, "0.#", "°C"));
            AppendKeyValue(builder, "CPU 最高核心温度", Format(snapshot.CpuMaxCoreTemperature, "0.#", "°C"));
            AppendKeyValue(builder, "CPU 封装功耗", Format(snapshot.CpuPower, "0.##", "W"));
            AppendKeyValue(builder, "CPU 核心电压", Format(snapshot.CpuVoltage, "0.###", "V"));
            AppendKeyValue(builder, "CPU 频率", $"{snapshot.CpuFrequencyMhz:0} MHz");
            AppendKeyValue(builder, "核心 / 线程", $"{snapshot.CpuCores} / {snapshot.CpuThreads}");
            AppendKeyValue(builder, "GPU 核心温度", Format(snapshot.GpuTemperature, "0.#", "°C"));
            AppendKeyValue(builder, "GPU 热点 / 显存温度", $"{Format(snapshot.GpuHotspotTemperature, "0.#", "°C")} / {Format(snapshot.GpuMemoryTemperature, "0.#", "°C")}");
            AppendKeyValue(builder, "GPU 功耗 / 上限", $"{Format(snapshot.GpuPower, "0.##", "W")} / {Format(snapshot.GpuPowerLimit, "0.##", "W")}");
            AppendKeyValue(builder, "GPU 风扇", $"{Format(snapshot.GpuFanRpm, "0", "RPM")} / {Format(snapshot.GpuFanPercent, "0.#", "%")}");
            AppendKeyValue(builder, "显存占用", $"{snapshot.GpuMemoryUsedMb:0.#} / {snapshot.GpuMemoryTotalMb:0.#} MB");
            AppendKeyValue(builder, "内存占用", $"{snapshot.RamUsedGb:0.0} / {snapshot.RamTotalGb:0.0} GB（{snapshot.RamLoad:0.#}%）");
            AppendKeyValue(builder, "传感器数量", $"{snapshot.Sensors.Count}");
            AppendKeyValue(builder, "温度 / 风扇 / 电压", $"{snapshot.TemperatureSensors.Count} / {snapshot.FanSensors.Count} / {snapshot.VoltageSensors.Count}");
            AppendKeyValue(builder, "物理磁盘健康记录", $"{snapshot.PhysicalDisks.Count}");
            builder.AppendLine("</div></div>");

            builder.AppendLine("<h2>逐核心负载</h2>");
            if (snapshot.CpuCoreLoads.Count == 0)
                builder.AppendLine("<div class=\"note warn\">未从 LibreHardwareMonitor 获得逐核心负载传感器。</div>");
            else
            {
                builder.AppendLine("<table><thead><tr><th>核心</th><th>负载</th><th>线程明细</th></tr></thead><tbody>");
                foreach (var core in snapshot.CpuCoreLoads)
                    builder.AppendLine($"<tr><td>{Escape(core.Label)}</td><td>{core.Load:0.#}%</td><td>{Escape(core.ThreadsText)}</td></tr>");
                builder.AppendLine("</tbody></table>");
            }

            builder.AppendLine("<h2>全部有效传感器</h2>");
            if (snapshot.Sensors.Count == 0)
                builder.AppendLine("<div class=\"note warn\">当前没有可用的传感器读数。</div>");
            else
            {
                builder.AppendLine("<table><thead><tr><th>传感器</th><th>硬件</th><th>分组</th><th>类别</th><th>读数</th></tr></thead><tbody>");
                foreach (var sensor in snapshot.Sensors)
                    builder.AppendLine($"<tr><td>{Escape(sensor.Name)}</td><td>{Escape(sensor.Hardware)}</td><td>{Escape(sensor.Group)}</td><td>{Escape(sensor.Category)}</td><td>{Escape(sensor.ValueText)}</td></tr>");
                builder.AppendLine("</tbody></table>");
            }
        }
        else
        {
            builder.AppendLine("<div class=\"note warn\">尚未完成首次采样，无法列出实时读数。</div>");
        }

        builder.AppendLine("<p class=\"muted\">说明：传感器是否可见取决于硬件、BIOS、驱动和权限。报告中“未发现”表示当前环境未暴露该数据，不代表硬件一定损坏。</p>");
        builder.AppendLine("</div></body></html>");
        return builder.ToString();
    }

    private static List<(string Text, bool Warning)> BuildConclusions(
        MetricSnapshot? snapshot,
        bool elevated,
        bool pawnIoInstalled)
    {
        var items = new List<(string Text, bool Warning)>();
        if (!elevated)
            items.Add(("当前为标准权限。CPU 温度、主板风扇、供电电压等传感器通常需要管理员模式；GPU、负载、内存等读数不受此限制。", true));
        else if (!pawnIoInstalled)
            items.Add(("当前具备管理员权限，但未检测到 PawnIO 传感器驱动。CPU 温度、主板风扇和电压通常需要该驱动。", true));

        if (snapshot == null)
        {
            items.Add(("尚未完成首次采样。", true));
            return items;
        }

        if (snapshot.CpuTemperature == null)
        {
            if (!elevated)
                items.Add(("当前为标准权限，未读取到 CPU 封装温度。启用管理员模式（及 PawnIO 驱动）后重新生成报告，可区分权限限制与硬件未暴露该传感器。", true));
            else if (!pawnIoInstalled)
                items.Add(("当前具备管理员权限但缺少 PawnIO 驱动，未读取到 CPU 封装温度。安装驱动后重新生成报告。", true));
            else
                items.Add(("已具备管理员权限和 PawnIO 驱动，但仍未读取到 CPU 封装温度。当前 CPU/主板/BIOS 可能未向 LibreHardwareMonitor 暴露该传感器。", true));
        }
        if (snapshot.FanSensors.Count == 0)
            items.Add(("未发现风扇转速传感器。独立显卡风扇有时仍可通过 NVML 读取，但主板风扇通常取决于 Super I/O 芯片支持情况。", false));
        if (snapshot.VoltageSensors.Count == 0)
            items.Add(("未发现电压传感器。主板供电轨读数取决于 Super I/O 与驱动支持。", false));
        if (!snapshot.GpuAvailable)
            items.Add(("未检测到可用的独立显卡读数，当前主要显示 CPU 与系统监控。", false));
        if (snapshot.PhysicalDisks.Count == 0)
            items.Add(("Windows 存储接口未返回物理磁盘健康信息，当前只能显示卷容量；这不影响 GPU、CPU 和内存监控。", false));
        if (snapshot.CpuCoreLoads.Count == 0)
            items.Add(("未获得逐核心负载数据，每核心热力图将显示为空。", false));
        return items;
    }

    private static void AppendKeyValue(StringBuilder builder, string key, string value) =>
        builder.AppendLine($"<div class=\"kv\"><span>{Escape(key)}</span><span>{Escape(value)}</span></div>");

    private static string Format(double? value, string format, string unit) =>
        value.HasValue ? value.Value.ToString(format, CultureInfo.InvariantCulture) + " " + unit : "--";

    private static string Escape(string value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
