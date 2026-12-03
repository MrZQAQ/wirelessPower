using System.Diagnostics;

namespace BatteryTray.Hid.Protocols;

internal sealed class RapooAdapter : IProtocolAdapter
{
    public string Name => "Rapoo";
    public int Priority => 20;

    public bool Matches(DeviceGroup group)
    {
        return group.Interfaces.Any(i =>
            i.VendorId == 0x24AE &&
            i.UsagePage == 0xFF00 &&
            i.Usage == 0x0002 &&
            i.InputReportLength >= 9) &&
            group.Interfaces.Any(i =>
                i.VendorId == 0x24AE &&
                i.UsagePage == 0xFF00 &&
                i.Usage == 0x000E &&
                i.OutputReportLength >= 9);
    }

    public PeripheralReading? TryRead(DeviceGroup group)
    {
        var statusIface = group.Interfaces.FirstOrDefault(i =>
            i.VendorId == 0x24AE && i.UsagePage == 0xFF00 &&
            i.Usage == 0x0002 && i.InputReportLength >= 9);
        var controlIface = group.Interfaces.FirstOrDefault(i =>
            i.VendorId == 0x24AE && i.UsagePage == 0xFF00 &&
            i.Usage == 0x000E && i.OutputReportLength >= 9);

        if (statusIface is null || controlIface is null)
        {
            return null;
        }

        // 24AE:466D 是鼠标插线后的有线模式。它不再响应查询，而是每隔约
        // 3 秒主动广播一次 07 42 ...；需要保持读句柄并耐心等待。
        bool wired = group.Interfaces.Any(i => i.ProductId == 0x466D);
        string source = wired ? "Rapoo 有线状态广播" : "Rapoo 状态广播";

        try
        {
            HidDevice status;
            try
            {
                // 有线模式只需要读取状态广播，不开写句柄，避免查询写失败干扰。
                status = HidDevice.Open(statusIface.Path, write: !wired);
            }
            catch (IOException)
            {
                status = HidDevice.Open(statusIface.Path, write: false);
            }

            using (status)
            {
                if (wired &&
                    ReadStatus(status, out int wiredLevel, out bool? wiredCharging, 5000))
                {
                    return ProtocolHelper.Success(
                        group, wiredLevel, wiredCharging, source,
                        PeripheralKind.Mouse, wired: true);
                }

                if (wired)
                {
                    // 状态包约每 3 秒一次；首次窗口偶尔会错过，换一个
                    // 新句柄再等一轮，避免把一次抖动显示成“未收到”。
                    using var retry = HidDevice.Open(statusIface.Path, write: false);
                    if (ReadStatus(retry, out int retryLevel, out bool? retryCharging, 5000))
                    {
                        return ProtocolHelper.Success(
                            group, retryLevel, retryCharging, source,
                            PeripheralKind.Mouse, wired: true);
                    }

                    return ProtocolHelper.Failure(
                        group, "未收到有线状态包（保持插线后重试）",
                        PeripheralKind.Mouse, source, wired: true);
                }

                using var control = HidDevice.Open(controlIface.Path, write: true);

                // 24AE:146D 上，向报告 7 写入 0x40/0x20 请求会立刻回一帧状态广播。
                // 某些固件上 WriteFile 返回失败但设备仍收到请求，所以这里忽略写入异常。
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    foreach (byte header in new byte[] { 0x40, 0x20 })
                    {
                        if (status.CanWrite)
                        {
                            try
                            {
                                byte[] request = new byte[statusIface.OutputReportLength];
                                request[0] = 0x07;
                                request[1] = header;
                                status.WriteOutput(request, allowHidDeeFallback: false);
                            }
                            catch (IOException)
                            {
                                // 设备可能已经收到请求；继续读状态。
                            }
                        }

                        if (ReadStatus(status, out int level, out bool? charging, 900))
                        {
                            return ProtocolHelper.Success(
                                group, level, charging, source, PeripheralKind.Mouse);
                        }
                    }

                    // 兼容只响应 A5A3 握手的旧固件：先握手，再新开读句柄。
                    byte[] unlock = new byte[controlIface.OutputReportLength];
                    unlock[0] = 0x06;
                    unlock[1] = 0xA5;
                    unlock[2] = 0xA3;
                    try
                    {
                        control.WriteOutput(unlock);
                    }
                    catch (IOException)
                    {
                        continue;
                    }

                    using var freshStatus = HidDevice.Open(statusIface.Path, write: false);
                    if (ReadStatus(freshStatus, out int legacyLevel, out bool? legacyCharging, 900))
                    {
                        return ProtocolHelper.Success(
                            group, legacyLevel, legacyCharging, source, PeripheralKind.Mouse);
                    }
                }

                return ProtocolHelper.Failure(
                    group, "未收到状态包（移动鼠标后重试）",
                    PeripheralKind.Mouse, source);
            }
        }
        catch (Exception ex)
        {
            return ProtocolHelper.Failure(
                group, $"读取失败：{ex.Message}",
                PeripheralKind.Mouse, source, wired);
        }
    }

    private static bool ReadStatus(
        HidDevice status, out int level, out bool? charging, int timeoutMs)
    {
        level = 0;
        charging = null;
        var timeout = Stopwatch.StartNew();
        while (timeout.ElapsedMilliseconds < timeoutMs)
        {
            byte[]? response = status.ReadInput(250);
            if (response is null || response.Length < 9 || response[0] != 0x07)
            {
                continue;
            }

            // 0x10 = VT3S 文档格式；0x20/0x40 = 旧接收器；0x42 = 有线模式。
            if (response[1] is not (0x10 or 0x20 or 0x40 or 0x42))
            {
                continue;
            }

            int value = response[8];
            if (!ProtocolHelper.IsValidLevel(value))
            {
                continue;
            }

            // 第 7 字节：1 = 放电；2/3 = 充电中（参考 VT3S 状态包）。
            int state = response[7];
            charging = state switch
            {
                2 or 3 => true,
                1 => false,
                _ => null
            };

            level = value;
            return true;
        }

        return false;
    }
}
