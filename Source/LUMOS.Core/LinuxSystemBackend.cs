using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LUMOS.Core;

public sealed class LinuxSystemBackend : ISystemBackend
{
    private const UInt16 EvKey = 1;
    private const UInt16 KeyVolumeDown = 114;
    private const UInt16 KeyVolumeUp = 115;
    private const UInt16 KeyPower = 116;
    private const UInt16 KeyBack = 158;
    private const UInt16 KeyHomepage = 172;
    private const UInt16 KeyCamera = 212;
    private const UInt16 KeySearch = 217;
    private const UInt16 KeyCameraFocus = 528;
    private const Int32 LongPressThresholdMs = 700;
    private const Int32 NavHoldThresholdMs = 450;

    private readonly CancellationTokenSource _cts = new();
    private readonly List<Thread> _evdevThreads = [];
    private Int32 _lastBrightnessPercent = 82;
    private Int32 _lastVolumePercent = 70;
    private Boolean _navKeyBacklightEnabled = true;
    private Boolean _hasPhysicalNavButtons;
    private Boolean _monitoringStarted;

    public Boolean IsSimulated => false;

    public event Action? PowerButtonShortPressed;

    public event Action? PowerButtonLongPressed;

    public event Action? HardwareBackPressed;

    public event Action? HardwareBackLongPressed;

    public event Action? HardwareHomePressed;

    public event Action? HardwareHomeLongPressed;

    public event Action? HardwareSearchPressed;

    public event Action? HardwareSearchLongPressed;

    public event Action? HardwareCameraFocusPressed;

    public event Action? HardwareCameraShutterPressed;

    public event Action? HardwareVolumeUpPressed;

    public event Action? HardwareVolumeDownPressed;

    public void StartMonitoring()
    {
        if (_monitoringStarted)
        {
            return;
        }

        _monitoringStarted = true;
        _hasPhysicalNavButtons = DetectPhysicalNavButtons();

        if (!Directory.Exists("/dev/input"))
        {
            return;
        }

        String[] eventFiles = Directory.GetFiles("/dev/input", "event*");
        for (Int32 i = 0; i < eventFiles.Length; i++)
        {
            String path = eventFiles[i];
            Thread thread = new(() => MonitorEvdevDevice(path, _cts.Token))
            {
                IsBackground = true,
                Name = $"evdev-{Path.GetFileName(path)}"
            };
            _evdevThreads.Add(thread);
            thread.Start();
        }
    }

    public HardwareTelemetrySnapshot ReadTelemetry()
    {
        (Int32 batteryPct, Int32 batteryMv, Boolean isCharging, Double tempC) = ReadBatteryAndThermal();
        (Boolean wifiUp, String ssid) = ReadWifiStatus();
        Boolean usbTerminal = File.Exists("/dev/ttyGS0") || Directory.Exists("/sys/class/net/usb0");
        Boolean modemReady = Directory.Exists("/sys/class/remoteproc/remoteproc2") || File.Exists("/dev/rpmsg_ctrl0");
        Boolean audioReady = Directory.Exists("/proc/asound/card0");
        String model = ReadFirstLine("/proc/device-tree/model") ?? "WPO Linux Phone";
        String kernel = ReadFirstLine("/proc/sys/kernel/osrelease") ?? Environment.OSVersion.VersionString;
        String display = !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            ? "Wayland"
            : (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ? "X11 (Xorg fbdev)" : "Linux Framebuffer");

        return new HardwareTelemetrySnapshot(
            BatteryPercent: batteryPct,
            BatteryMillivolts: batteryMv,
            IsCharging: isCharging,
            DieTempCelsius: tempC,
            HasPhysicalNavButtons: _hasPhysicalNavButtons,
            WifiConnected: wifiUp,
            WifiSsid: ssid,
            ModemReady: modemReady,
            GpsReady: modemReady,
            AudioCodecReady: audioReady,
            UsbTerminalActive: usbTerminal,
            BrightnessPercent: _lastBrightnessPercent,
            DeviceModel: model.TrimEnd('\0'),
            KernelVersion: kernel,
            DisplayServer: display);
    }

    public void SetBrightnessPercent(Int32 percent)
    {
        _lastBrightnessPercent = Math.Clamp(percent, 5, 100);
        ApplyLcdBrightness(_lastBrightnessPercent);
    }

    public void SetNavKeyBacklight(Boolean enabled)
    {
        _navKeyBacklightEnabled = enabled;
        ApplyKbdBacklight(enabled);
    }

    public void SetVolumePercent(Int32 percent)
    {
        _lastVolumePercent = Math.Clamp(percent, 0, 100);
        try
        {
            _ = RunCommandCapture("amixer", $"-q sset Master {_lastVolumePercent}%");
        }
        catch
        {
            // Ignore when amixer control name differs.
        }
    }

    public void SetDisplayBlank(Boolean blank)
    {
        try
        {
            ApplyLcdBrightness(blank ? 0 : _lastBrightnessPercent);
            ApplyKbdBacklight(!blank && _navKeyBacklightEnabled);
            if (File.Exists("/sys/class/graphics/fb0/blank"))
            {
                File.WriteAllText("/sys/class/graphics/fb0/blank", blank ? "1" : "0");
            }
        }
        catch
        {
            // Ignore when fb0 blanking is managed by compositor.
        }
    }

    private static void ApplyLcdBrightness(Int32 percent)
    {
        try
        {
            if (Directory.Exists("/sys/class/backlight"))
            {
                String[] dirs = Directory.GetDirectories("/sys/class/backlight");
                for (Int32 i = 0; i < dirs.Length; i++)
                {
                    WriteScaledBrightness(dirs[i], percent);
                }
            }

            // Lumia 1520 / WPO first-party PM8941 WLED3 driver exposes /sys/class/leds/wpo:lcd_backlight
            if (Directory.Exists("/sys/class/leds"))
            {
                String[] leds = Directory.GetDirectories("/sys/class/leds");
                for (Int32 i = 0; i < leds.Length; i++)
                {
                    String name = Path.GetFileName(leds[i]);
                    if (name.Contains("lcd", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("wled", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("display", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteScaledBrightness(leds[i], percent);
                    }
                }
            }
        }
        catch
        {
            // Ignore permission errors when running unprivileged.
        }
    }

    private static void ApplyKbdBacklight(Boolean enabled)
    {
        try
        {
            if (!Directory.Exists("/sys/class/leds"))
            {
                return;
            }

            String[] leds = Directory.GetDirectories("/sys/class/leds");
            for (Int32 i = 0; i < leds.Length; i++)
            {
                String name = Path.GetFileName(leds[i]);
                if (name.Contains("kbd", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("button", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("key", StringComparison.OrdinalIgnoreCase))
                {
                    WriteScaledBrightness(leds[i], enabled ? 100 : 0);
                }
            }
        }
        catch
        {
            // Ignore permission errors.
        }
    }

    private static void WriteScaledBrightness(String sysDir, Int32 percent)
    {
        String maxPath = Path.Combine(sysDir, "max_brightness");
        String curPath = Path.Combine(sysDir, "brightness");
        if (!File.Exists(curPath))
        {
            return;
        }

        Int32 maxVal = 255;
        if (File.Exists(maxPath) && Int32.TryParse(ReadFirstLine(maxPath), out Int32 parsedMax) && parsedMax > 0)
        {
            maxVal = parsedMax;
        }

        Int32 target = percent <= 0 ? 0 : Math.Max(1, (maxVal * Math.Clamp(percent, 1, 100)) / 100);
        File.WriteAllText(curPath, target.ToString(CultureInfo.InvariantCulture));
    }

    public IReadOnlyList<LinuxDesktopApp> DiscoverLinuxApps()
    {
        List<LinuxDesktopApp> results = [];
        HashSet<String> seenIds = new(StringComparer.OrdinalIgnoreCase);

        String[] searchDirs =
        [
            "/opt/wpo/apps",
            "/usr/share/applications",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "applications")
        ];

        for (Int32 d = 0; d < searchDirs.Length; d++)
        {
            if (!Directory.Exists(searchDirs[d]))
            {
                continue;
            }

            String[] files = Directory.GetFiles(searchDirs[d], "*.desktop");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            for (Int32 f = 0; f < files.Length; f++)
            {
                LinuxDesktopApp? parsed = ParseDesktopFile(files[f]);
                if (parsed is not null && seenIds.Add(parsed.Id))
                {
                    results.Add(parsed);
                }
            }
        }

        return results;
    }

    public IReadOnlyList<RunningWindowInfo> ListRunningLinuxWindows()
    {
        List<RunningWindowInfo> list = [];
        String? output = RunCommandCapture("wmctrl", "-lp");
        if (String.IsNullOrWhiteSpace(output))
        {
            return list;
        }

        String[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (Int32 i = 0; i < lines.Length; i++)
        {
            String line = lines[i].Trim();
            String[] parts = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5)
            {
                continue;
            }

            String wid = parts[0];
            String title = parts[4].Trim();
            if (title.Contains("WPO OS Shell", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Boolean isFirefox = title.Contains("Firefox", StringComparison.OrdinalIgnoreCase);
            list.Add(new RunningWindowInfo(
                WindowId: wid,
                Title: title,
                Subtitle: "Linux X11 Window",
                IsNativeLumui: false,
                NativeAppId: null,
                IconGlyph: isFirefox ? "\ue007" : "\uf2d2",
                IsBrandIcon: isFirefox));
        }

        return list;
    }

    public Boolean LaunchLinuxApp(LinuxDesktopApp app, out String statusMessage)
    {
        if (!app.IsInstalled)
        {
            statusMessage = $"{app.Name} is not installed yet. Open 'Linux App Catalog' to install package '{app.AptPackageName}'.";
            return false;
        }

        try
        {
            String sanitized = StripDesktopFieldCodes(app.ExecCommand);
            ProcessStartInfo psi = new()
            {
                FileName = "/bin/sh",
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add($"nohup {sanitized} >/tmp/wpo-app-{app.Id}.log 2>&1 &");
            Process.Start(psi);
            statusMessage = $"Launched Linux app: {app.Name}.";
            return true;
        }
        catch (Exception ex)
        {
            statusMessage = $"Failed to launch {app.Name}: {ex.Message}";
            return false;
        }
    }

    public Boolean FocusLinuxWindow(String windowId, out String statusMessage)
    {
        String? output = RunCommandCapture("wmctrl", $"-i -a {windowId}");
        statusMessage = output is not null ? $"Focused Linux window {windowId}." : $"Unable to focus window {windowId} (wmctrl unavailable).";
        return output is not null;
    }

    public Boolean CloseLinuxWindow(String windowId, out String statusMessage)
    {
        String? output = RunCommandCapture("wmctrl", $"-i -c {windowId}");
        statusMessage = output is not null ? $"Requested close for Linux window {windowId}." : $"Unable to close window {windowId}.";
        return output is not null;
    }

    public async Task<(Boolean Success, String Output)> InstallLinuxPackageAsync(String packageName, CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrWhiteSpace(packageName) || !IsSafePackageName(packageName))
        {
            return (false, "Invalid WPO bundle name.");
        }

        const String wpoInstaller = "/opt/wpo/bin/wpo-app-install";
        if (!File.Exists(wpoInstaller))
        {
            return (false, $"WPO bundle installer not yet staged for '{packageName}'. Place a .wpoapp bundle in /opt/wpo/apps.");
        }

        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = wpoInstaller,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add(packageName);

            using Process? process = Process.Start(psi);
            if (process is null)
            {
                return (false, "Could not start WPO bundle installer.");
            }

            String stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            String stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            String combined = String.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
            return (process.ExitCode == 0, combined.Trim());
        }
        catch (Exception ex)
        {
            return (false, $"WPO bundle install failed: {ex.Message}");
        }
    }

    public void SpeakAccessibility(String text)
    {
        if (String.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            String ttsBinary = File.Exists("/usr/bin/espeak-ng") ? "/usr/bin/espeak-ng" : "/usr/bin/spd-say";
            if (!File.Exists(ttsBinary))
            {
                return;
            }

            ProcessStartInfo psi = new()
            {
                FileName = ttsBinary,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(text);
            Process.Start(psi);
        }
        catch
        {
            // TTS is best-effort when no speech daemon is installed.
        }
    }

    public String RequestPowerAction(OsPowerState targetState)
    {
        try
        {
            if (targetState == OsPowerState.RebootingToUsbBootloader)
            {
                if (Directory.Exists("/boot"))
                {
                    File.WriteAllText("/boot/wpo-next-usb", "1\n");
                }

                RunCommandCapture("/sbin/reboot", String.Empty);
                return "Rebooting to WPO-USB Bootloader...";
            }

            if (targetState == OsPowerState.Rebooting)
            {
                RunCommandCapture("/sbin/reboot", String.Empty);
                return "Rebooting WPO Linux...";
            }

            if (targetState == OsPowerState.PoweringOff)
            {
                RunCommandCapture("/sbin/poweroff", String.Empty);
                return "Powering off device...";
            }
        }
        catch (Exception ex)
        {
            return $"Power command failed: {ex.Message}";
        }

        return "Power action completed.";
    }

    private void MonitorEvdevDevice(String devicePath, CancellationToken token)
    {
        Int32 eventSize = IntPtr.Size == 4 ? 16 : 24;
        Int32 typeOffset = IntPtr.Size == 4 ? 8 : 16;
        Byte[] buffer = new Byte[eventSize];
        DateTimeOffset? powerPressedAt = null;
        Boolean longPressFired = false;
        Dictionary<UInt16, DateTimeOffset> navPressedAt = [];
        HashSet<UInt16> navHoldFired = [];

        try
        {
            using FileStream stream = new(devicePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            while (!token.IsCancellationRequested)
            {
                Int32 read = stream.Read(buffer, 0, eventSize);
                if (read < eventSize)
                {
                    break;
                }

                UInt16 evType = BitConverter.ToUInt16(buffer, typeOffset);
                UInt16 evCode = BitConverter.ToUInt16(buffer, typeOffset + 2);
                Int32 evValue = BitConverter.ToInt32(buffer, typeOffset + 4);

                if (evType != EvKey)
                {
                    continue;
                }

                if (evCode == KeyPower)
                {
                    if (evValue == 1)
                    {
                        powerPressedAt = DateTimeOffset.UtcNow;
                        longPressFired = false;

                        DateTimeOffset capturedPress = powerPressedAt.Value;
                        _ = Task.Delay(LongPressThresholdMs, token).ContinueWith(
                            _ =>
                            {
                                if (powerPressedAt == capturedPress && !longPressFired)
                                {
                                    longPressFired = true;
                                    PowerButtonLongPressed?.Invoke();
                                }
                            },
                            token,
                            TaskContinuationOptions.OnlyOnRanToCompletion,
                            TaskScheduler.Default);
                    }
                    else if (evValue == 0)
                    {
                        Boolean wasLong = longPressFired || (powerPressedAt.HasValue && (DateTimeOffset.UtcNow - powerPressedAt.Value).TotalMilliseconds >= LongPressThresholdMs);
                        powerPressedAt = null;
                        if (!wasLong)
                        {
                            PowerButtonShortPressed?.Invoke();
                        }
                    }
                }
                else if (evCode == KeyBack || evCode == KeyHomepage || evCode == KeySearch)
                {
                    if (evValue == 1)
                    {
                        DateTimeOffset now = DateTimeOffset.UtcNow;
                        navPressedAt[evCode] = now;
                        navHoldFired.Remove(evCode);
                        UInt16 capturedCode = evCode;
                        _ = Task.Delay(NavHoldThresholdMs, token).ContinueWith(
                            _ =>
                            {
                                if (navPressedAt.TryGetValue(capturedCode, out DateTimeOffset ts) && ts == now && !navHoldFired.Contains(capturedCode))
                                {
                                    navHoldFired.Add(capturedCode);
                                    DispatchNavKey(capturedCode, isHold: true);
                                }
                            },
                            token,
                            TaskContinuationOptions.OnlyOnRanToCompletion,
                            TaskScheduler.Default);
                    }
                    else if (evValue == 0)
                    {
                        Boolean wasHold = navHoldFired.Remove(evCode);
                        navPressedAt.Remove(evCode);
                        if (!wasHold)
                        {
                            DispatchNavKey(evCode, isHold: false);
                        }
                    }
                }
                else if (evValue == 1)
                {
                    if (evCode == KeyCameraFocus)
                    {
                        HardwareCameraFocusPressed?.Invoke();
                    }
                    else if (evCode == KeyCamera)
                    {
                        HardwareCameraShutterPressed?.Invoke();
                    }
                    else if (evCode == KeyVolumeUp)
                    {
                        HardwareVolumeUpPressed?.Invoke();
                    }
                    else if (evCode == KeyVolumeDown)
                    {
                        HardwareVolumeDownPressed?.Invoke();
                    }
                }
            }
        }
        catch
        {
            // Non-readable input device or shutdown.
        }
    }

    private void DispatchNavKey(UInt16 keyCode, Boolean isHold)
    {
        if (keyCode == KeyBack)
        {
            if (isHold)
            {
                HardwareBackLongPressed?.Invoke();
            }
            else
            {
                HardwareBackPressed?.Invoke();
            }
        }
        else if (keyCode == KeyHomepage)
        {
            if (isHold)
            {
                HardwareHomeLongPressed?.Invoke();
            }
            else
            {
                HardwareHomePressed?.Invoke();
            }
        }
        else if (keyCode == KeySearch)
        {
            if (isHold)
            {
                HardwareSearchLongPressed?.Invoke();
            }
            else
            {
                HardwareSearchPressed?.Invoke();
            }
        }
    }

    private static Boolean DetectPhysicalNavButtons()
    {
        try
        {
            // Known Lumia hardware with dedicated capacitive Back / Windows / Search buttons
            String? dtModel = ReadFirstLine("/proc/device-tree/model");
            if (!String.IsNullOrWhiteSpace(dtModel) &&
                (dtModel.Contains("Lumia 1520", StringComparison.OrdinalIgnoreCase) ||
                 dtModel.Contains("RM-940", StringComparison.OrdinalIgnoreCase) ||
                 dtModel.Contains("Lumia 520", StringComparison.OrdinalIgnoreCase) ||
                 dtModel.Contains("RM-914", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (!Directory.Exists("/sys/class/input"))
            {
                return false;
            }

            String[] events = Directory.GetDirectories("/sys/class/input", "event*");
            for (Int32 i = 0; i < events.Length; i++)
            {
                String capFile = Path.Combine(events[i], "device", "capabilities", "key");
                if (!File.Exists(capFile))
                {
                    continue;
                }

                String? caps = ReadFirstLine(capFile);
                if (!String.IsNullOrWhiteSpace(caps) && HasKeyCapability(caps, KeyBack))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Default to showing virtual nav bar when hardware probing is inconclusive.
        }

        return false;
    }

    private static Boolean HasKeyCapability(String hexWordsLine, Int32 keyCode)
    {
        String[] words = hexWordsLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Int32 bitsPerWord = IntPtr.Size * 8;
        Int32 wordIndexFromRight = keyCode / bitsPerWord;
        Int32 bitIndex = keyCode % bitsPerWord;
        Int32 arrayIndex = words.Length - 1 - wordIndexFromRight;

        if (arrayIndex < 0 || arrayIndex >= words.Length)
        {
            return false;
        }

        if (UInt64.TryParse(words[arrayIndex], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out UInt64 mask))
        {
            return (mask & (1UL << bitIndex)) != 0;
        }

        return false;
    }

    private static (Int32 Percent, Int32 Millivolts, Boolean IsCharging, Double TempC) ReadBatteryAndThermal()
    {
        // 1) Standard Linux power_supply (generic devices & mainline drivers)
        if (Directory.Exists("/sys/class/power_supply"))
        {
            String[] supplies = Directory.GetDirectories("/sys/class/power_supply");
            for (Int32 i = 0; i < supplies.Length; i++)
            {
                String type = ReadFirstLine(Path.Combine(supplies[i], "type")) ?? String.Empty;
                if (!String.Equals(type, "Battery", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                String? capText = ReadFirstLine(Path.Combine(supplies[i], "capacity"));
                String? status = ReadFirstLine(Path.Combine(supplies[i], "status"));
                String? uvText = ReadFirstLine(Path.Combine(supplies[i], "voltage_now"));

                if (Int32.TryParse(capText, out Int32 cap))
                {
                    Int32 mv = Int32.TryParse(uvText, out Int32 uv) ? uv / 1000 : 3800;
                    Boolean charging = String.Equals(status, "Charging", StringComparison.OrdinalIgnoreCase) ||
                                       String.Equals(status, "Full", StringComparison.OrdinalIgnoreCase);
                    return (Math.Clamp(cap, 0, 100), mv, charging, ReadThermalCelsius());
                }
            }
        }

        // 2) PM8941 2-point calibrated VADC + IADC fallback (dynamically discovered IIO devices on RM-940)
        String? vadcDir = LumosHardwareSensors.FindVadcDir();
        if (!String.IsNullOrEmpty(vadcDir) &&
            Int32.TryParse(ReadFirstLine(Path.Combine(vadcDir, "in_voltage6_raw")), out Int32 vbatRaw) &&
            Int32.TryParse(ReadFirstLine(Path.Combine(vadcDir, "in_voltage9_raw")), out Int32 ref625) &&
            Int32.TryParse(ReadFirstLine(Path.Combine(vadcDir, "in_voltage10_raw")), out Int32 ref1250) &&
            ref1250 > ref625)
        {
            Double adcMv = (((vbatRaw - ref625) * 625.0) / (ref1250 - ref625)) + 625.0;
            Int32 vbatMv = (Int32)Math.Round(adcMv * 3.0);
            String? chargeStatus = ReadFirstLine("/sys/class/power_supply/smbb-bif/status");
            Boolean isFull = String.Equals(chargeStatus, "Full", StringComparison.OrdinalIgnoreCase);
            Boolean charging = isFull || String.Equals(chargeStatus, "Charging", StringComparison.OrdinalIgnoreCase);

            Double currentMa = 0.0;
            String? iadcDir = LumosHardwareSensors.FindIadcDir();
            if (!String.IsNullOrEmpty(iadcDir) &&
                Double.TryParse(ReadFirstLine(Path.Combine(iadcDir, "in_current0_raw")), NumberStyles.Float, CultureInfo.InvariantCulture, out Double iRaw))
            {
                Double iScale = 0.001;
                if (Double.TryParse(ReadFirstLine(Path.Combine(iadcDir, "in_current0_scale")), NumberStyles.Float, CultureInfo.InvariantCulture, out Double parsedScale) && parsedScale > 0)
                {
                    iScale = parsedScale;
                }

                currentMa = iRaw * iScale;
            }

            Double irDropMv = charging ? Math.Clamp(Math.Abs(currentMa) * 0.085, 0.0, 140.0) : 0.0;
            Int32 ocvMv = (Int32)Math.Round(vbatMv - irDropMv);
            Int32 pct = isFull ? 100 : EstimateLiHvPercent(ocvMv);

            Double tempC = 38.0;
            if (Int32.TryParse(ReadFirstLine(Path.Combine(vadcDir, "in_temp8_input")), out Int32 milliC))
            {
                tempC = milliC / 1000.0;
            }

            return (pct, vbatMv, charging, tempC);
        }

        return (72, 3970, false, ReadThermalCelsius());
    }

    private static Int32 EstimateLiHvPercent(Int32 mv)
    {
        ReadOnlySpan<(Int32 Mv, Int32 Pct)> table =
        [
            (3250, 1),
            (3420, 5),
            (3520, 12),
            (3620, 20),
            (3690, 30),
            (3740, 40),
            (3790, 50),
            (3860, 60),
            (3950, 70),
            (4060, 80),
            (4180, 90),
            (4300, 100)
        ];

        if (mv <= table[0].Mv) return table[0].Pct;
        if (mv >= table[^1].Mv) return table[^1].Pct;
        for (Int32 i = 1; i < table.Length; i++)
        {
            if (mv <= table[i].Mv)
            {
                Int32 loMv = table[i - 1].Mv;
                Int32 hiMv = table[i].Mv;
                Int32 loPct = table[i - 1].Pct;
                Int32 hiPct = table[i].Pct;
                return loPct + (((mv - loMv) * (hiPct - loPct)) / Math.Max(1, hiMv - loMv));
            }
        }

        return 100;
    }

    private static Double ReadThermalCelsius()
    {
        String? raw = ReadFirstLine("/sys/class/thermal/thermal_zone0/temp");
        if (Int32.TryParse(raw, out Int32 milliC))
        {
            return milliC > 200 ? milliC / 1000.0 : milliC;
        }

        return 36.0;
    }

    private static (Boolean Connected, String Ssid) ReadWifiStatus()
    {
        String? oper = ReadFirstLine("/sys/class/net/wlan0/operstate");
        Boolean up = String.Equals(oper, "up", StringComparison.OrdinalIgnoreCase);
        if (!up)
        {
            return (false, "Disconnected");
        }

        String? ssid = RunCommandCapture("iwgetid", "-r");
        return (true, String.IsNullOrWhiteSpace(ssid) ? "Wi-Fi Connected" : ssid.Trim());
    }

    private static LinuxDesktopApp? ParseDesktopFile(String filePath)
    {
        try
        {
            String[] lines = File.ReadAllLines(filePath);
            Boolean inEntry = false;
            String? name = null;
            String? comment = null;
            String? exec = null;
            String? categories = null;
            Boolean noDisplay = false;

            for (Int32 i = 0; i < lines.Length; i++)
            {
                String line = lines[i].Trim();
                if (line.StartsWith('['))
                {
                    inEntry = String.Equals(line, "[Desktop Entry]", StringComparison.Ordinal);
                    continue;
                }

                if (!inEntry)
                {
                    continue;
                }

                if (line.StartsWith("NoDisplay=true", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Hidden=true", StringComparison.OrdinalIgnoreCase))
                {
                    noDisplay = true;
                }
                else if (line.StartsWith("Name=", StringComparison.Ordinal) && name is null)
                {
                    name = line[5..].Trim();
                }
                else if (line.StartsWith("Comment=", StringComparison.Ordinal) && comment is null)
                {
                    comment = line[8..].Trim();
                }
                else if (line.StartsWith("Exec=", StringComparison.Ordinal) && exec is null)
                {
                    exec = line[5..].Trim();
                }
                else if (line.StartsWith("Categories=", StringComparison.Ordinal) && categories is null)
                {
                    categories = line[11..].Trim();
                }
            }

            if (noDisplay || String.IsNullOrWhiteSpace(name) || String.IsNullOrWhiteSpace(exec))
            {
                return null;
            }

            String id = Path.GetFileNameWithoutExtension(filePath);
            Boolean isFirefox = id.Contains("firefox", StringComparison.OrdinalIgnoreCase) || name.Contains("Firefox", StringComparison.OrdinalIgnoreCase);
            String category = isFirefox ? "Web" : (categories?.Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Linux");

            return new LinuxDesktopApp(
                Id: id,
                Name: name,
                Description: comment ?? "Installed Linux Application",
                ExecCommand: exec,
                Category: category,
                IconGlyph: isFirefox ? "\ue007" : "\uf17c",
                AccentColorKey: isFirefox ? "BandAmber" : "BandCobalt",
                IsBrandIcon: true,
                IsInstalled: true,
                AptPackageName: null);
        }
        catch
        {
            return null;
        }
    }

    private static void AddSuggestedIfMissing(
        List<LinuxDesktopApp> list,
        HashSet<String> seenIds,
        String id,
        String name,
        String description,
        String exec,
        String category,
        String icon,
        String accentKey,
        Boolean isBrand,
        String aptPackage)
    {
        if (seenIds.Contains(id))
        {
            return;
        }

        Boolean binaryExists = File.Exists($"/usr/bin/{aptPackage}") || File.Exists($"/bin/{aptPackage}");
        list.Add(new LinuxDesktopApp(id, name, description, exec, category, icon, accentKey, isBrand, binaryExists, aptPackage));
        seenIds.Add(id);
    }

    private static String StripDesktopFieldCodes(String exec)
    {
        StringBuilder sb = new(exec.Length);
        for (Int32 i = 0; i < exec.Length; i++)
        {
            if (exec[i] == '%' && i + 1 < exec.Length)
            {
                i++;
                continue;
            }

            sb.Append(exec[i]);
        }

        return sb.ToString().Trim();
    }

    private static Boolean IsSafePackageName(String packageName)
    {
        for (Int32 i = 0; i < packageName.Length; i++)
        {
            Char ch = packageName[i];
            Boolean ok = (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '+' || ch == '.';
            if (!ok)
            {
                return false;
            }
        }

        return packageName.Length > 0 && packageName.Length <= 80;
    }

    private static String? ReadFirstLine(String path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using StreamReader reader = new(path);
            return reader.ReadLine()?.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static String? RunCommandCapture(String fileName, String arguments)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            String output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
