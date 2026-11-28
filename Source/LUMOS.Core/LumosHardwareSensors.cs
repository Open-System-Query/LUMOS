using System.Globalization;

namespace LUMOS.Core;

public readonly record struct AccelReading(
    Boolean HasAccel,
    Double AccelX,
    Double AccelY,
    Double AccelZ);

public sealed record ThermalZoneReading(
    String Name,
    Double TempCelsius);

public sealed record HardwareSensorsSnapshot(
    Boolean HasAccel,
    String AccelName,
    Double AccelX,
    Double AccelY,
    Double AccelZ,
    Double AccelMagnitudeG,
    Double PitchDegrees,
    Double RollDegrees,
    Boolean HasGyro,
    String GyroName,
    Double GyroXDps,
    Double GyroYDps,
    Double GyroZDps,
    Boolean HasMag,
    String MagName,
    Double MagXUt,
    Double MagYUt,
    Double MagZUt,
    Double MagFieldUt,
    Double MagTempCelsius,
    Double HeadingDegrees,
    String HeadingCardinal,
    Boolean HasLightProx,
    String LightProxName,
    Int32 AmbientLux,
    Int32 ProximityRaw,
    Boolean ProximityNear,
    Int32 BatteryPercent,
    Int32 BatteryMillivolts,
    Int32 BatteryCurrentMa,
    Boolean BatteryCharging,
    Double PmicTempCelsius,
    Double CpuTempCelsius,
    IReadOnlyList<ThermalZoneReading> ThermalZones);

/// <summary>
/// Dynamic Linux IIO + thermal + power_supply sensor engine for Nokia Lumia 1520 (RM-940)
/// and generic Linux phones. Auto-discovers sysfs IIO devices regardless of probe index
/// (PM8941 VADC/IADC, Avago APDS-9930 ALS/Prox, ST LIS2HH12 Accel, ST L3G4ISH Gyro,
/// ALPS HSCDTD008A Magnetometer), applies DT mount-matrix transforms and RM-940 factory
/// 3x3 soft-iron magnetometer calibration, and computes tilt-compensated compass heading.
/// </summary>
public static class LumosHardwareSensors
{
    private const String IioRoot = "/sys/bus/iio/devices";

    // Nokia Lumia 1520 RM-940 factory 3x3 soft-iron matrix (Nokia.Driver_qcSensors.Bandit_LTE_ATT.reg, /10000)
    private static readonly Double[] Rm940SoftIron =
    [
        0.9818, -0.0425,  0.0011,
       -0.0334,  1.0093, -0.0100,
       -0.0060, -0.0091,  1.0106
    ];

    private static readonly Object DiscoveryLock = new();
    private static Boolean _discovered;
    private static Int64 _lastScanMs;
    private static String? _accelDir;
    private static String _accelName = String.Empty;
    private static Double[] _accelMatrix = IdentityMatrix();
    private static Double _accelScaleX = 0.000598;
    private static Double _accelScaleY = 0.000598;
    private static Double _accelScaleZ = 0.000598;
    private static String? _gyroDir;
    private static String _gyroName = String.Empty;
    private static Double[] _gyroMatrix = IdentityMatrix();
    private static String? _magDir;
    private static String _magName = String.Empty;
    private static Double[] _magMatrix = IdentityMatrix();
    private static String? _alsDir;
    private static String _alsName = String.Empty;
    private static String? _vadcDir;
    private static String? _iadcDir;

    private static readonly Object AccelSync = new();
    private static AccelReading _cachedAccel;
    private static Int64 _bgAccelDemandUntilMs;
    private static Int32 _bgAccelStarted;

    private static HardwareSensorsSnapshot? _cachedSnapshot;
    private static Int32 _snapshotInFlight;
    private static Int32 _alsInFlight;
    private static Int32 _cachedAlsLux = -1;
    private static Boolean _hasCachedAls;
    private static readonly HardwareSensorsSnapshot EmptySnapshot = new(
        HasAccel: false, AccelName: String.Empty, AccelX: 0.0, AccelY: 0.0, AccelZ: 9.81, AccelMagnitudeG: 1.0,
        PitchDegrees: 0.0, RollDegrees: 0.0,
        HasGyro: false, GyroName: String.Empty, GyroXDps: 0.0, GyroYDps: 0.0, GyroZDps: 0.0,
        HasMag: false, MagName: String.Empty, MagXUt: 0.0, MagYUt: 0.0, MagZUt: 0.0, MagFieldUt: 0.0, MagTempCelsius: 0.0,
        HeadingDegrees: 0.0, HeadingCardinal: "N",
        HasLightProx: false, LightProxName: String.Empty, AmbientLux: 0, ProximityRaw: 0, ProximityNear: false,
        BatteryPercent: 75, BatteryMillivolts: 3970, BatteryCurrentMa: 0, BatteryCharging: false,
        PmicTempCelsius: 36.0, CpuTempCelsius: 36.0, ThermalZones: Array.Empty<ThermalZoneReading>());

    public static AccelReading ReadAccelOnly()
    {
        EnsureDiscovered();
        if (!String.IsNullOrEmpty(_accelDir) &&
            TryReadDouble(Path.Combine(_accelDir, "in_accel_x_raw"), out Double rx) &&
            TryReadDouble(Path.Combine(_accelDir, "in_accel_y_raw"), out Double ry) &&
            TryReadDouble(Path.Combine(_accelDir, "in_accel_z_raw"), out Double rz))
        {
            ApplyMatrix(_accelMatrix, rx * _accelScaleX, ry * _accelScaleY, rz * _accelScaleZ, out Double ax, out Double ay, out Double az);
            return new AccelReading(true, ax, ay, az);
        }

        return default;
    }

    public static void KeepBackgroundAccelAlive(Int32 leaseMs = 1500)
    {
        Volatile.Write(ref _bgAccelDemandUntilMs, Environment.TickCount64 + Math.Clamp(leaseMs, 300, 10000));
        if (Interlocked.CompareExchange(ref _bgAccelStarted, 1, 0) == 0)
        {
            Thread worker = new(RunBackgroundAccelLoop)
            {
                IsBackground = true,
                Name = "lumos-accel"
            };
            worker.Start();
        }
    }

    public static void PauseBackgroundAccel()
    {
        Volatile.Write(ref _bgAccelDemandUntilMs, 0);
    }

    public static AccelReading GetCachedAccel()
    {
        lock (AccelSync)
        {
            return _cachedAccel;
        }
    }

    public static HardwareSensorsSnapshot GetCachedSnapshotOrDefault()
    {
        return Volatile.Read(ref _cachedSnapshot) ?? EmptySnapshot;
    }

    public static void RequestAsyncSnapshotRefresh()
    {
        if (Interlocked.CompareExchange(ref _snapshotInFlight, 1, 0) != 0)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(static _ =>
        {
            try
            {
                HardwareSensorsSnapshot snap = ReadSnapshot();
                Volatile.Write(ref _cachedSnapshot, snap);
                if (snap.HasAccel)
                {
                    lock (AccelSync)
                    {
                        _cachedAccel = new AccelReading(true, snap.AccelX, snap.AccelY, snap.AccelZ);
                    }
                }
            }
            catch
            {
                // Ignore transient sensor poll failures.
            }
            finally
            {
                Interlocked.Exchange(ref _snapshotInFlight, 0);
            }
        });
    }

    private static void RunBackgroundAccelLoop()
    {
        while (true)
        {
            if (Environment.TickCount64 > Volatile.Read(ref _bgAccelDemandUntilMs))
            {
                Thread.Sleep(250);
                continue;
            }

            try
            {
                AccelReading sample = ReadAccelOnly();
                lock (AccelSync)
                {
                    _cachedAccel = sample;
                }
            }
            catch
            {
                // Ignore transient IIO read errors.
            }

            Thread.Sleep(140);
        }
    }

    public static Boolean TryReadAmbientLuxOnly(out Int32 lux)
    {
        EnsureDiscovered();
        if (!String.IsNullOrEmpty(_alsDir) &&
            (TryReadDouble(Path.Combine(_alsDir, "in_illuminance0_input"), out Double d) ||
             TryReadDouble(Path.Combine(_alsDir, "in_illuminance_input"), out d) ||
             TryReadDouble(Path.Combine(_alsDir, "in_illuminance_raw"), out d)))
        {
            lux = Math.Max(0, (Int32)Math.Round(d));
            return true;
        }

        lux = 0;
        return false;
    }

    public static Boolean TryGetCachedAmbientLux(out Int32 lux)
    {
        if (Volatile.Read(ref _hasCachedAls))
        {
            lux = Volatile.Read(ref _cachedAlsLux);
            return lux >= 0;
        }

        lux = 0;
        return false;
    }

    public static void RequestAsyncAmbientLuxRefresh()
    {
        if (Interlocked.CompareExchange(ref _alsInFlight, 1, 0) != 0)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(static _ =>
        {
            try
            {
                if (TryReadAmbientLuxOnly(out Int32 lux))
                {
                    Volatile.Write(ref _cachedAlsLux, Math.Max(0, lux));
                    Volatile.Write(ref _hasCachedAls, true);
                }
            }
            catch
            {
                // Ignore transient IIO ALS read errors.
            }
            finally
            {
                Interlocked.Exchange(ref _alsInFlight, 0);
            }
        });
    }

    public static String? FindVadcDir()
    {
        EnsureDiscovered();
        return _vadcDir;
    }

    public static String? FindIadcDir()
    {
        EnsureDiscovered();
        return _iadcDir;
    }

    public static Int32 ReadAmbientLux(Int32 fallback = 180)
    {
        EnsureDiscovered();
        if (String.IsNullOrEmpty(_alsDir))
        {
            return fallback;
        }

        String? raw = ReadFirstLine(Path.Combine(_alsDir, "in_illuminance0_input"));
        if (Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 lux))
        {
            return Math.Clamp(lux, 0, 100000);
        }

        return fallback;
    }

    public static HardwareSensorsSnapshot ReadSnapshot()
    {
        EnsureDiscovered();

        Boolean hasAccel = false;
        Double ax = 0.0;
        Double ay = 0.0;
        Double az = 9.81;
        Double accelG = 1.0;
        Double pitchDeg = 0.0;
        Double rollDeg = 0.0;

        if (!String.IsNullOrEmpty(_accelDir) &&
            TryReadDouble(Path.Combine(_accelDir, "in_accel_x_raw"), out Double rx) &&
            TryReadDouble(Path.Combine(_accelDir, "in_accel_y_raw"), out Double ry) &&
            TryReadDouble(Path.Combine(_accelDir, "in_accel_z_raw"), out Double rz))
        {
            Double sx = ReadChannelScale(_accelDir, "in_accel_scale", "in_accel_x_scale", 0.000598);
            Double sy = ReadChannelScale(_accelDir, "in_accel_scale", "in_accel_y_scale", sx);
            Double sz = ReadChannelScale(_accelDir, "in_accel_scale", "in_accel_z_scale", sx);
            ApplyMatrix(_accelMatrix, rx * sx, ry * sy, rz * sz, out ax, out ay, out az);
            Double mag = Math.Sqrt((ax * ax) + (ay * ay) + (az * az));
            accelG = mag / 9.80665;
            if (mag > 0.2)
            {
                rollDeg = Math.Atan2(ax, Math.Sqrt((ay * ay) + (az * az))) * (180.0 / Math.PI);
                pitchDeg = Math.Atan2(ay, Math.Sqrt((ax * ax) + (az * az))) * (180.0 / Math.PI);
            }

            hasAccel = true;
        }

        Boolean hasGyro = false;
        Double gx = 0.0;
        Double gy = 0.0;
        Double gz = 0.0;

        if (!String.IsNullOrEmpty(_gyroDir) &&
            TryReadDouble(Path.Combine(_gyroDir, "in_anglvel_x_raw"), out Double grx) &&
            TryReadDouble(Path.Combine(_gyroDir, "in_anglvel_y_raw"), out Double gry) &&
            TryReadDouble(Path.Combine(_gyroDir, "in_anglvel_z_raw"), out Double grz))
        {
            Double gs = ReadChannelScale(_gyroDir, "in_anglvel_scale", "in_anglvel_x_scale", 0.000152716);
            ApplyMatrix(_gyroMatrix, grx * gs, gry * gs, grz * gs, out Double gxRad, out Double gyRad, out Double gzRad);
            const Double radToDeg = 180.0 / Math.PI;
            gx = gxRad * radToDeg;
            gy = gyRad * radToDeg;
            gz = gzRad * radToDeg;
            hasGyro = true;
        }

        Boolean hasMag = false;
        Double mx = 0.0;
        Double my = 0.0;
        Double mz = 0.0;
        Double magFieldUt = 0.0;
        Double magTempC = 0.0;
        Double headingDeg = 0.0;

        if (!String.IsNullOrEmpty(_magDir) &&
            TryReadDouble(Path.Combine(_magDir, "in_magn_x_raw"), out Double mrx) &&
            TryReadDouble(Path.Combine(_magDir, "in_magn_y_raw"), out Double mry) &&
            TryReadDouble(Path.Combine(_magDir, "in_magn_z_raw"), out Double mrz))
        {
            // Linux IIO magnetometers report Gauss; 1 Gauss = 100 microtesla (uT)
            Double ms = ReadChannelScale(_magDir, "in_magn_scale", "in_magn_x_scale", 0.0015);
            Double rawUx = mrx * ms * 100.0;
            Double rawUy = mry * ms * 100.0;
            Double rawUz = mrz * ms * 100.0;

            if (_magName.Contains("hscdtd", StringComparison.OrdinalIgnoreCase))
            {
                ApplyMatrix(Rm940SoftIron, rawUx, rawUy, rawUz, out Double cx, out Double cy, out Double cz);
                ApplyMatrix(_magMatrix, cx, cy, cz, out mx, out my, out mz);
            }
            else
            {
                ApplyMatrix(_magMatrix, rawUx, rawUy, rawUz, out mx, out my, out mz);
            }

            magFieldUt = Math.Sqrt((mx * mx) + (my * my) + (mz * mz));

            if (TryReadDouble(Path.Combine(_magDir, "in_temp_input"), out Double mtMilli))
            {
                magTempC = mtMilli > 200.0 ? mtMilli / 1000.0 : mtMilli;
            }

            if (hasAccel && accelG > 0.25)
            {
                Double rollRad = Math.Atan2(ax, az);
                Double pitchRad = Math.Atan2(-ay, Math.Sqrt((ax * ax) + (az * az)));
                Double cosP = Math.Cos(pitchRad);
                Double sinP = Math.Sin(pitchRad);
                Double cosR = Math.Cos(rollRad);
                Double sinR = Math.Sin(rollRad);

                Double xh = (mx * cosP) + (mz * sinP);
                Double yh = (mx * sinR * sinP) + (my * cosR) - (mz * sinR * cosP);
                headingDeg = Math.Atan2(yh, xh) * (180.0 / Math.PI);
            }
            else
            {
                headingDeg = Math.Atan2(mx, my) * (180.0 / Math.PI);
            }

            headingDeg = ((headingDeg % 360.0) + 360.0) % 360.0;
            hasMag = true;
        }

        Boolean hasAls = false;
        Int32 lux = 0;
        Int32 proxRaw = 0;
        Boolean proxNear = false;

        if (!String.IsNullOrEmpty(_alsDir))
        {
            if (Int32.TryParse(ReadFirstLine(Path.Combine(_alsDir, "in_illuminance0_input")), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsedLux))
            {
                lux = Math.Clamp(parsedLux, 0, 100000);
                hasAls = true;
            }

            if (Int32.TryParse(ReadFirstLine(Path.Combine(_alsDir, "in_proximity0_raw")), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsedProx))
            {
                proxRaw = parsedProx;
                proxNear = parsedProx >= 280;
                hasAls = true;
            }
        }

        (Int32 batPct, Int32 batMv, Int32 batMa, Boolean batChg, Double pmicC) = ReadPowerMetrics();
        List<ThermalZoneReading> zones = ReadThermalZones(out Double cpuTempC);

        return new HardwareSensorsSnapshot(
            HasAccel: hasAccel,
            AccelName: _accelName,
            AccelX: ax,
            AccelY: ay,
            AccelZ: az,
            AccelMagnitudeG: accelG,
            PitchDegrees: pitchDeg,
            RollDegrees: rollDeg,
            HasGyro: hasGyro,
            GyroName: _gyroName,
            GyroXDps: gx,
            GyroYDps: gy,
            GyroZDps: gz,
            HasMag: hasMag,
            MagName: _magName,
            MagXUt: mx,
            MagYUt: my,
            MagZUt: mz,
            MagFieldUt: magFieldUt,
            MagTempCelsius: magTempC,
            HeadingDegrees: headingDeg,
            HeadingCardinal: DegreesToCardinal(headingDeg),
            HasLightProx: hasAls,
            LightProxName: _alsName,
            AmbientLux: lux,
            ProximityRaw: proxRaw,
            ProximityNear: proxNear,
            BatteryPercent: batPct,
            BatteryMillivolts: batMv,
            BatteryCurrentMa: batMa,
            BatteryCharging: batChg,
            PmicTempCelsius: pmicC,
            CpuTempCelsius: cpuTempC,
            ThermalZones: zones);
    }

    public static String DegreesToCardinal(Double deg)
    {
        Double norm = ((deg % 360.0) + 360.0) % 360.0;
        Int32 idx = (Int32)Math.Floor((norm + 22.5) / 45.0) & 7;
        return idx switch
        {
            0 => "N",
            1 => "NE",
            2 => "E",
            3 => "SE",
            4 => "S",
            5 => "SW",
            6 => "W",
            _ => "NW"
        };
    }

    private static void EnsureDiscovered()
    {
        Int64 now = Environment.TickCount64;
        if (_discovered && (!String.IsNullOrEmpty(_accelDir) && !String.IsNullOrEmpty(_gyroDir) && !String.IsNullOrEmpty(_magDir)))
        {
            return;
        }

        if (_discovered && (now - _lastScanMs) < 4000)
        {
            return;
        }

        lock (DiscoveryLock)
        {
            if (_discovered && (Environment.TickCount64 - _lastScanMs) < 4000)
            {
                return;
            }

            _lastScanMs = Environment.TickCount64;
            _discovered = true;

            if (!OperatingSystem.IsLinux() || !Directory.Exists(IioRoot))
            {
                return;
            }

            try
            {
                String[] devs = Directory.GetDirectories(IioRoot, "iio:device*");
                Array.Sort(devs, StringComparer.Ordinal);
                for (Int32 i = 0; i < devs.Length; i++)
                {
                    String dir = devs[i];
                    String name = ReadFirstLine(Path.Combine(dir, "name")) ?? Path.GetFileName(dir);

                    if (File.Exists(Path.Combine(dir, "in_accel_x_raw")))
                    {
                        _accelDir = dir;
                        _accelName = name;
                        _accelMatrix = ReadMountMatrix(dir);
                        TryRaiseAccelSamplingFrequency(dir);
                        _accelScaleX = ReadChannelScale(dir, "in_accel_scale", "in_accel_x_scale", 0.000598);
                        _accelScaleY = ReadChannelScale(dir, "in_accel_scale", "in_accel_y_scale", _accelScaleX);
                        _accelScaleZ = ReadChannelScale(dir, "in_accel_scale", "in_accel_z_scale", _accelScaleX);
                    }

                    if (File.Exists(Path.Combine(dir, "in_anglvel_x_raw")))
                    {
                        _gyroDir = dir;
                        _gyroName = name;
                        _gyroMatrix = ReadMountMatrix(dir);
                    }

                    if (File.Exists(Path.Combine(dir, "in_magn_x_raw")))
                    {
                        _magDir = dir;
                        _magName = name;
                        _magMatrix = ReadMountMatrix(dir);
                    }

                    if (File.Exists(Path.Combine(dir, "in_illuminance0_input")) || File.Exists(Path.Combine(dir, "in_proximity0_raw")))
                    {
                        _alsDir = dir;
                        _alsName = name;
                    }

                    if (File.Exists(Path.Combine(dir, "in_voltage6_raw")) && File.Exists(Path.Combine(dir, "in_voltage9_raw")))
                    {
                        _vadcDir = dir;
                    }

                    if (File.Exists(Path.Combine(dir, "in_current0_raw")))
                    {
                        _iadcDir = dir;
                    }
                }
            }
            catch
            {
                // Ignore transient sysfs read errors.
            }
        }
    }

    private static (Int32 Pct, Int32 Mv, Int32 Ma, Boolean Charging, Double PmicC) ReadPowerMetrics()
    {
        Int32 mv = 3970;
        Int32 ma = 0;
        Int32 pct = 75;
        Boolean charging = false;
        Double pmicC = 36.0;

        try
        {
            if (!String.IsNullOrEmpty(_vadcDir) &&
                Int32.TryParse(ReadFirstLine(Path.Combine(_vadcDir, "in_voltage6_raw")), out Int32 vbatRaw) &&
                Int32.TryParse(ReadFirstLine(Path.Combine(_vadcDir, "in_voltage9_raw")), out Int32 ref625) &&
                Int32.TryParse(ReadFirstLine(Path.Combine(_vadcDir, "in_voltage10_raw")), out Int32 ref1250) &&
                ref1250 > ref625)
            {
                Double adcMv = (((vbatRaw - ref625) * 625.0) / (ref1250 - ref625)) + 625.0;
                mv = (Int32)Math.Round(adcMv * 3.0);

                if (Int32.TryParse(ReadFirstLine(Path.Combine(_vadcDir, "in_temp8_input")), out Int32 milliC))
                {
                    pmicC = milliC / 1000.0;
                }
            }

            if (!String.IsNullOrEmpty(_iadcDir) &&
                TryReadDouble(Path.Combine(_iadcDir, "in_current0_raw"), out Double iRaw))
            {
                Double iScale = ReadChannelScale(_iadcDir, "in_current0_scale", "in_current_scale", 0.001);
                ma = (Int32)Math.Round(iRaw * iScale);
            }

            String? chargeStatus = ReadFirstLine("/sys/class/power_supply/smbb-bif/status");
            Boolean isFull = String.Equals(chargeStatus, "Full", StringComparison.OrdinalIgnoreCase);
            charging = isFull || String.Equals(chargeStatus, "Charging", StringComparison.OrdinalIgnoreCase);
            Double irDrop = charging ? Math.Clamp(Math.Abs(ma) * 0.085, 0.0, 140.0) : 0.0;
            Int32 ocvMv = (Int32)Math.Round(mv - irDrop);
            pct = isFull ? 100 : Math.Clamp((Int32)Math.Round(((ocvMv - 3350.0) / (4300.0 - 3350.0)) * 100.0), 1, 100);
        }
        catch
        {
            // Keep safe defaults.
        }

        return (pct, mv, ma, charging, pmicC);
    }

    private static List<ThermalZoneReading> ReadThermalZones(out Double maxCpuTempC)
    {
        List<ThermalZoneReading> list = [];
        maxCpuTempC = 36.0;
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/sys/class/thermal"))
        {
            return list;
        }

        try
        {
            String[] dirs = Directory.GetDirectories("/sys/class/thermal", "thermal_zone*");
            Array.Sort(dirs, StringComparer.Ordinal);
            Double maxT = 0.0;
            for (Int32 i = 0; i < dirs.Length && list.Count < 16; i++)
            {
                String type = ReadFirstLine(Path.Combine(dirs[i], "type")) ?? Path.GetFileName(dirs[i]);
                if (Int32.TryParse(ReadFirstLine(Path.Combine(dirs[i], "temp")), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 raw))
                {
                    Double c = raw > 200 ? raw / 1000.0 : raw;
                    if (c > -20.0 && c < 130.0)
                    {
                        list.Add(new ThermalZoneReading(type, c));
                        if (c > maxT) maxT = c;
                    }
                }
            }

            if (maxT > 1.0)
            {
                maxCpuTempC = maxT;
            }
        }
        catch
        {
            // Ignore thermal sysfs errors.
        }

        return list;
    }

    private static void TryRaiseAccelSamplingFrequency(String dir)
    {
        try
        {
            String freqPath = Path.Combine(dir, "sampling_frequency");
            String availPath = Path.Combine(dir, "sampling_frequency_available");
            if (!File.Exists(freqPath) || !File.Exists(availPath))
            {
                return;
            }

            String avail = File.ReadAllText(availPath);
            String[] tokens = avail.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            for (Int32 i = 0; i < tokens.Length; i++)
            {
                if (String.Equals(tokens[i], "100", StringComparison.Ordinal))
                {
                    File.WriteAllText(freqPath, "100");
                    return;
                }
            }
        }
        catch
        {
            // Keep kernel default ODR if sysfs attribute is read-only.
        }
    }

    private static Double[] ReadMountMatrix(String dir)
    {
        String[] candidates =
        [
            Path.Combine(dir, "mount_matrix"),
            Path.Combine(dir, "in_mount_matrix"),
            Path.Combine(dir, "in_accel_mount_matrix"),
            Path.Combine(dir, "in_anglvel_mount_matrix"),
            Path.Combine(dir, "in_magn_mount_matrix")
        ];

        for (Int32 c = 0; c < candidates.Length; c++)
        {
            if (!File.Exists(candidates[c])) continue;
            try
            {
                String text = File.ReadAllText(candidates[c]).Trim();
                String[] parts = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 9)
                {
                    Double[] m = new Double[9];
                    Boolean ok = true;
                    for (Int32 i = 0; i < 9; i++)
                    {
                        if (!Double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out m[i]))
                        {
                            ok = false;
                            break;
                        }
                    }

                    if (ok) return m;
                }
            }
            catch
            {
                // Fall back to identity.
            }
        }

        return IdentityMatrix();
    }

    private static void ApplyMatrix(Double[] m, Double x, Double y, Double z, out Double ox, out Double oy, out Double oz)
    {
        ox = (m[0] * x) + (m[1] * y) + (m[2] * z);
        oy = (m[3] * x) + (m[4] * y) + (m[5] * z);
        oz = (m[6] * x) + (m[7] * y) + (m[8] * z);
    }

    private static Double[] IdentityMatrix() => [1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0];

    private static Double ReadChannelScale(String dir, String primaryFile, String secondaryFile, Double fallback)
    {
        if (TryReadDouble(Path.Combine(dir, primaryFile), out Double s1) && Math.Abs(s1) > 1e-12) return s1;
        if (TryReadDouble(Path.Combine(dir, secondaryFile), out Double s2) && Math.Abs(s2) > 1e-12) return s2;
        return fallback;
    }

    private static Boolean TryReadDouble(String path, out Double value)
    {
        value = 0.0;
        String? raw = ReadFirstLine(path);
        return !String.IsNullOrWhiteSpace(raw) &&
               Double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static String? ReadFirstLine(String path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using StreamReader sr = new(path);
            return sr.ReadLine()?.Trim();
        }
        catch
        {
            return null;
        }
    }
}
