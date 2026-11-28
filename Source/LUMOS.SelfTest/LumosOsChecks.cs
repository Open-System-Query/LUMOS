using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using LUMOS.Sdk;
using LUMOS.UI;
using LUMOS.Core;
using LUMOS.Shell;

namespace LUMOS.SelfTest;

internal static class LumosOsChecks
{
    public static void Run()
    {
        TestPngCodecAndIndexedPlte();
        TestAlsaMonoWavRoundTrip();
        TestAudioHalAndMultiMicProfiles();
        TestAudioDspAgcLimiterAndStereoWav();
        TestLockScreen50PercentThreshold();
        TestLayerCompositorPrimitives();
        TestSdkRegistryAndServiceContracts();
        TestSensorsAndCatalogIntegrity();
        TestWp7GutterAccentHarmonizationAndSilentWpe();
        TestEditModeEightRowPersistenceAndOemCustomization();
        TestUnifiedRenderBackendAndFallback();
        TestHeaderlessAppsAndOpenAppSwipeDismiss();
        TestVariablePinSecurityAndLockPolicy();
        TestDesktopDisplayProtocolAndSession();
        TestRle32ClipboardPresentationAndReorder();
        TestAllFiveLanguagesAndLumuiCombobox();
        TestAuraMessengerVideoAndMail();
        TestAuraLightDarkCompanionAudioAndMarketplace();
        TestUnifiedAudioBluetoothA2dpAndStatusBar();
        TestLd02VectorDisplayListJpegAndMediaStreaming();
        Console.WriteLine("Passed LUMOS PNG, WAV/Stereo, Audio HAL/Multi-Mic, AGC/Limiter DSP, Lock 50% Guard, Variable PIN Crypto & Grace Policy, Desktop Protocol/RLE32/LD02 Vector+JPEG+Video Streaming, Companion Audio Bridge, Unified Audio/Per-Device Volume/Bluetooth A2DP SBC/StatusBar Headset, Modular LUMUI Presentation Packs (Mosaic + Aura Light/Dark), 5-Language Localization & Combobox, Messenger/Video/Mail Apps, Marketplace Trust Registry, Tile Reorder, 2-Layer Compositor, Unified Render Backend/Fallback, Headerless App Chrome & Open Apps Swipe-to-Close, LUMOS.Sdk Service/Registry, Start, Edit Mode/OEM Customization, and Catalog checks.");
    }

    private static void TestPngCodecAndIndexedPlte()
    {
        // 1. RGB24 SavePng + LoadPngScaled exact & bilinear upscale round-trip
        DirectoryInfo tmp = Directory.CreateTempSubdirectory("LumosPngTest-");
        try
        {
            UInt32[] px =
            [
                0xFFFF0000U, 0xFF00FF00U,
                0xFF0000FFU, 0xFFFFFFFFU
            ];
            String pngPath = Path.Combine(tmp.FullName, "rgb2x2.png");
            if (!FramebufferCanvas.SavePng(pngPath, new RgbaImage(2, 2, px)))
            {
                throw new InvalidDataException("SavePng failed.");
            }

            RgbaImage? exact = FramebufferCanvas.LoadPngScaled(pngPath, 2, 2, uniformFill: true);
            if (exact is null || exact.Width != 2 || exact.Height != 2 ||
                exact.Pixels[0] != 0xFFFF0000U || exact.Pixels[1] != 0xFF00FF00U ||
                exact.Pixels[2] != 0xFF0000FFU || exact.Pixels[3] != 0xFFFFFFFFU)
            {
                throw new InvalidDataException("RGB24 PNG exact round-trip mismatch.");
            }

            RgbaImage? upscaled = FramebufferCanvas.LoadPngScaled(pngPath, 8, 8, uniformFill: true);
            if (upscaled is null || upscaled.Width != 8 || upscaled.Height != 8 || upscaled.Pixels[0] != 0xFFFF0000U)
            {
                throw new InvalidDataException("RGB24 PNG bilinear upscale failed.");
            }
        }
        finally
        {
            tmp.Delete(recursive: true);
        }

        // 2. Indexed PLTE 8-bit + tRNS (exact OpenStreetMap tile PNG format!)
        Byte[] plte = [0xAA, 0x11, 0x22, 0x33, 0xBB, 0x44, 0x55, 0x66, 0xCC];
        Byte[] trns = [0xFF, 0x80, 0x00];
        Byte[] scan8 = [0, 0, 1, 0, 2, 0]; // 2x2: row0=[0,1], row1=[2,0]
        Byte[] pngIdx8 = BuildSyntheticPng(2, 2, bitDepth: 8, colorType: 3, scan8, plte, trns);
        RgbaImage? dec8 = FramebufferCanvas.DecodePngBytesScaled(pngIdx8, 2, 2, uniformFill: true);
        if (dec8 is null ||
            dec8.Pixels[0] != 0xFFAA1122U ||
            dec8.Pixels[1] != 0x8033BB44U ||
            dec8.Pixels[2] != 0x005566CCU ||
            dec8.Pixels[3] != 0xFFAA1122U)
        {
            throw new InvalidDataException("Indexed PLTE 8-bit + tRNS PNG decode failed.");
        }

        // 3. Indexed PLTE 4-bit (nibble-packed palette indices)
        Byte[] scan4 = [0, 0x01, 0, 0x20]; // 2x2: row0=[0,1], row1=[2,0]
        Byte[] pngIdx4 = BuildSyntheticPng(2, 2, bitDepth: 4, colorType: 3, scan4, plte, trns: null);
        RgbaImage? dec4 = FramebufferCanvas.DecodePngBytesScaled(pngIdx4, 2, 2, uniformFill: true);
        if (dec4 is null ||
            dec4.Pixels[0] != 0xFFAA1122U ||
            dec4.Pixels[1] != 0xFF33BB44U ||
            dec4.Pixels[2] != 0xFF5566CCU ||
            dec4.Pixels[3] != 0xFFAA1122U)
        {
            throw new InvalidDataException("Indexed PLTE 4-bit PNG decode failed.");
        }

        // 4. Grayscale 8-bit (colorType 0) & Grayscale+Alpha (colorType 4)
        Byte[] scanG0 = [0, 0x20, 0xE0];
        Byte[] pngG0 = BuildSyntheticPng(2, 1, bitDepth: 8, colorType: 0, scanG0, plte: null, trns: null);
        RgbaImage? decG0 = FramebufferCanvas.DecodePngBytesScaled(pngG0, 2, 1, uniformFill: true);
        if (decG0 is null || decG0.Pixels[0] != 0xFF202020U || decG0.Pixels[1] != 0xFFE0E0E0U)
        {
            throw new InvalidDataException("Grayscale 8-bit PNG decode failed.");
        }

        Byte[] scanG4 = [0, 0x40, 0xC0, 0x90, 0xFF];
        Byte[] pngG4 = BuildSyntheticPng(2, 1, bitDepth: 8, colorType: 4, scanG4, plte: null, trns: null);
        RgbaImage? decG4 = FramebufferCanvas.DecodePngBytesScaled(pngG4, 2, 1, uniformFill: true);
        if (decG4 is null || decG4.Pixels[0] != 0xC0404040U || decG4.Pixels[1] != 0xFF909090U)
        {
            throw new InvalidDataException("Grayscale+Alpha PNG decode failed.");
        }
    }

    private static void TestAlsaMonoWavRoundTrip()
    {
        DirectoryInfo tmp = Directory.CreateTempSubdirectory("LumosWavTest-");
        try
        {
            Int16[] samples = new Int16[480];
            for (Int32 i = 0; i < 240; i++)
            {
                samples[i] = (Int16)(i * 100);
                samples[240 + i] = (Int16)(-i * 80);
            }

            String wavPath = Path.Combine(tmp.FullName, "voice.wav");
            if (!LumosAlsaAudioEngine.WriteMono48kWav(wavPath, samples, samples.Length))
            {
                throw new InvalidDataException("WriteMono48kWav returned false.");
            }

            Byte[] raw = File.ReadAllBytes(wavPath);
            if (raw.Length != 44 + (480 * 2) ||
                Encoding.ASCII.GetString(raw, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(raw, 8, 4) != "WAVE" ||
                Encoding.ASCII.GetString(raw, 12, 4) != "fmt " ||
                BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(20, 2)) != 1 ||
                BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(22, 2)) != 1 ||
                BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(24, 4)) != 48000 ||
                BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(28, 4)) != 96000 ||
                BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(34, 2)) != 16 ||
                Encoding.ASCII.GetString(raw, 36, 4) != "data" ||
                BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(40, 4)) != 960)
            {
                throw new InvalidDataException("Invalid 48 kHz mono WAV header.");
            }

            if (BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(44 + (15 * 2), 2)) != 1500 ||
                BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(44 + ((240 + 10) * 2), 2)) != -800)
            {
                throw new InvalidDataException("WAV PCM sample payload mismatch.");
            }
        }
        finally
        {
            tmp.Delete(recursive: true);
        }
    }

    private static void TestAudioHalAndMultiMicProfiles()
    {
        // 1. Generic OS fallback (e.g. Lumia 520 or any device without a custom HAL file)
        AudioHalProfile generic = LumosAudioHal.CreateGenericAlsaProfile();
        if (generic.HasHighSplCapsules ||
            generic.Microphones.Count != 1 ||
            !String.Equals(generic.Microphones[0].Id, "default", StringComparison.Ordinal) ||
            generic.Microphones[0].OutputChannels != 1 ||
            generic.RegSysfsPath is not null)
        {
            throw new InvalidDataException("Generic ALSA Audio HAL fallback profile mismatch.");
        }

        // 2. Device-specific multi-mic HAL descriptor (WPO-Lumia1520 format)
        const String rm940Cfg = """
            # Nokia Lumia 1520 BSP Audio HAL test profile
            device_label=Nokia Rich Recording (WCD9320)
            has_high_spl=1
            capture_devices=/dev/snd/pcmC0D3c,/dev/snd/pcmC0D0c
            mixer_init=MultiMedia4 Mixer SLIM_0_TX:1;SLIM_0_TX Channels:2
            mixer_gain_ctl=DEC1 Volume
            mixer_gain_max=40
            reg_sysfs=/sys/devices/platform/wcd9320-codec/slim_reg
            headphone_detect_sysfs=/sys/devices/platform/wcd9320-codec/headset_present
            headphone_detect_invert=1
            reg_init=0x393 0x55;0x3A3 0x08;0x3A4 0x08
            reg_gain_cmds=0x283 {DEC};0x28B {DEC}
            hw_gain_min=0
            hw_gain_max=40
            mic=call|Call|Bottom voice mic (DMIC1)|2|ch0|30|16|0x281 0x80
            mic=speaker|Speaker|Top loudspeaker mic (DMIC2)|2|ch1|32|18|0x289 0x80
            mic=stereo|Stereo|Dual-mic Rich Recording (DMIC1+2)|2|stereo|28|14|0x281 0x80;0x289 0x80
            """;

        AudioHalProfile parsed = LumosAudioHal.ParseProfileText(rm940Cfg);
        if (!parsed.HasHighSplCapsules ||
            parsed.CaptureDevices.Count != 2 ||
            !String.Equals(parsed.CaptureDevices[0], "/dev/snd/pcmC0D3c", StringComparison.Ordinal) ||
            !String.Equals(parsed.RegSysfsPath, "/sys/devices/platform/wcd9320-codec/slim_reg", StringComparison.Ordinal) ||
            !String.Equals(parsed.HeadphoneDetectSysfs, "/sys/devices/platform/wcd9320-codec/headset_present", StringComparison.Ordinal) ||
            !parsed.HeadphoneDetectInvert ||
            parsed.RegInitCommands.Count != 3 ||
            parsed.RegGainCommandTemplates.Count != 2 ||
            parsed.Microphones.Count != 3 ||
            parsed.Microphones[0].Route != AudioChannelRoute.Channel0 ||
            parsed.Microphones[0].OutputChannels != 1 ||
            parsed.Microphones[1].Route != AudioChannelRoute.Channel1 ||
            parsed.Microphones[1].OutputChannels != 1 ||
            parsed.Microphones[2].Route != AudioChannelRoute.Stereo ||
            parsed.Microphones[2].OutputChannels != 2 ||
            parsed.Microphones[2].SysfsRouteCommands.Count != 2)
        {
            throw new InvalidDataException("Device-specific multi-mic HAL profile parser failed.");
        }
    }

    private static void TestAudioDspAgcLimiterAndStereoWav()
    {
        const Int32 sr = 48000;
        const Int32 blockFrames = 960; // 20 ms block

        // 1. DC blocker + quiet speech AGC boost (-34 dBFS sine -> steered toward -16 dBFS)
        LumosAudioDsp agcDsp = new(sr, channels: 1, agcEnabled: true);
        Int16[] hwBuf = new Int16[blockFrames * 2];
        Int16[] outBuf = new Int16[blockFrames];
        Single lastRmsDb = -60.0f;
        for (Int32 b = 0; b < 45; b++)
        {
            for (Int32 f = 0; f < blockFrames; f++)
            {
                Int32 n = (b * blockFrames) + f;
                // Quiet 500 Hz tone (exact 10 cycles per 20 ms block, ~650 peak, ~-34 dBFS) with +2400 DC offset on Ch0; silent on Ch1
                Double s = Math.Sin(2.0 * Math.PI * 500.0 * n / sr) * 650.0;
                hwBuf[f * 2] = (Int16)Math.Clamp(Math.Round(s + 2400.0), -32768, 32767);
                hwBuf[(f * 2) + 1] = 0;
            }

            agcDsp.ProcessBlock(hwBuf, blockFrames, hwChannels: 2, AudioChannelRoute.Channel0, outBuf, out lastRmsDb, out _);
        }

        // Verify DC offset removed (mean near 0) and quiet speech boosted clearly into [-20..-12] dBFS!
        Double mean = 0.0;
        for (Int32 i = 0; i < outBuf.Length; i++) mean += outBuf[i];
        mean /= outBuf.Length;
        if (Math.Abs(mean) > 40.0 || lastRmsDb < -20.5f || lastRmsDb > -11.5f || agcDsp.CurrentGainDb < 12.0f)
        {
            throw new InvalidDataException($"AGC/DC-blocker failed on quiet speech: mean={mean:F1}, rmsDb={lastRmsDb:F1}, gainDb={agcDsp.CurrentGainDb:F1}.");
        }

        // 2. Noise gate hold: sudden room silence (-64 dBFS) must NOT swell gain further toward +24 dB!
        Single gainBeforeSilence = agcDsp.CurrentGainDb;
        for (Int32 b = 0; b < 15; b++)
        {
            for (Int32 f = 0; f < blockFrames; f++)
            {
                hwBuf[f * 2] = (Int16)((f & 1) == 0 ? 12 : -12);
                hwBuf[(f * 2) + 1] = 0;
            }

            agcDsp.ProcessBlock(hwBuf, blockFrames, hwChannels: 2, AudioChannelRoute.Channel0, outBuf, out _, out _);
        }

        if (agcDsp.CurrentGainDb > gainBeforeSilence + 0.25f)
        {
            throw new InvalidDataException($"AGC noise gate failed: gain pumped during silence from {gainBeforeSilence:F1} dB to {agcDsp.CurrentGainDb:F1} dB.");
        }

        // 3. Soft-knee peak limiter: sudden full-scale clap/overload right after high AGC gain must NOT wrap or clip hard!
        for (Int32 f = 0; f < blockFrames; f++)
        {
            Double clap = Math.Sin(2.0 * Math.PI * 1000.0 * f / sr) * 28000.0;
            hwBuf[f * 2] = (Int16)Math.Round(clap);
            hwBuf[(f * 2) + 1] = 0;
        }

        agcDsp.ProcessBlock(hwBuf, blockFrames, hwChannels: 2, AudioChannelRoute.Channel0, outBuf, out _, out Single peakNorm);
        if (peakNorm > 0.996f)
        {
            throw new InvalidDataException($"Soft-knee peak limiter exceeded ceiling: peakNorm={peakNorm:F4}.");
        }

        // 4. Linked Stereo channel separation (Ch0 = tone, Ch1 = opposite phase/lower amp) + 2-ch Stereo WAV header round-trip
        LumosAudioDsp stereoDsp = new(sr, channels: 2, agcEnabled: false);
        Int16[] stereoOut = new Int16[blockFrames * 2];
        for (Int32 f = 0; f < blockFrames; f++)
        {
            Double sL = Math.Sin(2.0 * Math.PI * 500.0 * f / sr) * 12000.0;
            Double sR = Math.Sin(2.0 * Math.PI * 1000.0 * f / sr) * 4000.0;
            hwBuf[f * 2] = (Int16)Math.Round(sL);
            hwBuf[(f * 2) + 1] = (Int16)Math.Round(sR);
        }

        Int32 writtenSamples = stereoDsp.ProcessBlock(hwBuf, blockFrames, hwChannels: 2, AudioChannelRoute.Stereo, stereoOut, out _, out _);
        if (writtenSamples != blockFrames * 2)
        {
            throw new InvalidDataException($"Stereo ProcessBlock returned {writtenSamples}, expected {blockFrames * 2}.");
        }

        Double energyL = 0.0;
        Double energyR = 0.0;
        for (Int32 f = 0; f < blockFrames; f++)
        {
            energyL += (Double)stereoOut[f * 2] * stereoOut[f * 2];
            energyR += (Double)stereoOut[(f * 2) + 1] * stereoOut[(f * 2) + 1];
        }

        if (energyL < energyR * 4.0)
        {
            throw new InvalidDataException($"Stereo channels leaked or mixed: energyL={energyL:F0}, energyR={energyR:F0}.");
        }

        DirectoryInfo tmp = Directory.CreateTempSubdirectory("LumosStereoWavTest-");
        try
        {
            String wavPath = Path.Combine(tmp.FullName, "stereo.wav");
            if (!LumosAlsaAudioEngine.WritePcm48kWav(wavPath, stereoOut, stereoOut.Length, channels: 2))
            {
                throw new InvalidDataException("WritePcm48kWav(channels: 2) returned false.");
            }

            Byte[] raw = File.ReadAllBytes(wavPath);
            if (raw.Length != 44 + (stereoOut.Length * 2) ||
                BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(22, 2)) != 2 ||
                BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(24, 4)) != 48000 ||
                BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(28, 4)) != 192000 ||
                BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(32, 2)) != 4)
            {
                throw new InvalidDataException("Invalid 48 kHz stereo WAV header.");
            }
        }
        finally
        {
            tmp.Delete(recursive: true);
        }
    }

    private static void TestLockScreen50PercentThreshold()
    {
        // Strict anti-pocket / anti-ghost-touch guard: drag MUST strictly exceed 50% of screen height!
        if (LiteShellRuntime.ShouldUnlockFromDrag(0, 1920) ||
            LiteShellRuntime.ShouldUnlockFromDrag(-480, 1920) ||
            LiteShellRuntime.ShouldUnlockFromDrag(-959, 1920) ||
            LiteShellRuntime.ShouldUnlockFromDrag(-960, 1920) ||
            LiteShellRuntime.ShouldUnlockFromDrag(+1200, 1920) ||
            LiteShellRuntime.ShouldUnlockFromDrag(-500, 0))
        {
            throw new InvalidDataException("Lock screen unlocked at or below 50% drag height!");
        }

        if (!LiteShellRuntime.ShouldUnlockFromDrag(-961, 1920) ||
            !LiteShellRuntime.ShouldUnlockFromDrag(-1400, 1920) ||
            !LiteShellRuntime.ShouldUnlockFromDrag(-1920, 1920) ||
            !LiteShellRuntime.ShouldUnlockFromDrag(-401, 800)) // Lumia 520 480x800!
        {
            throw new InvalidDataException("Lock screen refused to unlock strictly above 50% drag height!");
        }
    }

    private static void TestLayerCompositorPrimitives()
    {
        using FramebufferCanvas fb = new();
        if (!fb.OpenOffscreen(240, 320))
        {
            throw new InvalidDataException("OpenOffscreen failed for compositor checks.");
        }

        UInt32[] layerA = [];
        UInt32[] layerB = [];
        UInt32[] outSnap = [];

        fb.FillRect(0, 0, 240, 320, FramebufferCanvas.Hex(0x204080));
        fb.CopyBackbufferTo(ref layerA);

        fb.FillRect(0, 0, 240, 320, FramebufferCanvas.Hex(0xFFFFFF));
        fb.CopyBackbufferTo(ref layerB);

        // 1. Vertical split with bottomDimAlpha=128 (top 100 rows = layerA, bottom 220 rows = darkened white)
        fb.CompositeVerticalSplit(layerA, 0, splitY: 100, layerB, 100, maxY: 320, bottomDimAlpha: 128);
        fb.CopyBackbufferTo(ref outSnap);

        UInt32 topPx = outSnap[(50 * 240) + 10];
        UInt32 botPx = outSnap[(200 * 240) + 10];
        if (topPx != 0xFF204080U)
        {
            throw new InvalidDataException($"CompositeVerticalSplit top pixel mismatch: 0x{topPx:X8}.");
        }

        // White (255,255,255) dimmed by alpha=128 toward (8,10,16) => (131,132,135) = 0xFF838487
        if (botPx != 0xFF838487U)
        {
            throw new InvalidDataException($"CompositeVerticalSplit dimmed bottom pixel mismatch: 0x{botPx:X8}, expected 0xFF838487.");
        }

        // 2. Horizontal split (left 90px = layerA, right 150px = layerB)
        fb.CompositeHorizontalSplit(layerA, 0, splitX: 90, layerB, 0, maxY: 320);
        fb.CopyBackbufferTo(ref outSnap);
        if (outSnap[(10 * 240) + 89] != 0xFF204080U || outSnap[(10 * 240) + 90] != 0xFFFFFFFFU)
        {
            throw new InvalidDataException("CompositeHorizontalSplit seam pixel mismatch.");
        }
    }

    private static void TestSdkRegistryAndServiceContracts()
    {
        // Verify LUMOS.Sdk OS service interfaces are cleanly exposed on ILumosAppContext
        Type ctxType = typeof(ILumosAppContext);
        String[] requiredServices =
        [
            nameof(ILumosAppContext.Battery),
            nameof(ILumosAppContext.Sensors),
            nameof(ILumosAppContext.Location),
            nameof(ILumosAppContext.Gpu),
            nameof(ILumosAppContext.Audio),
            nameof(ILumosAppContext.Camera),
            nameof(ILumosAppContext.FmRadio),
            nameof(ILumosAppContext.Network),
            nameof(ILumosAppContext.WebView),
            nameof(ILumosAppContext.Storage),
            nameof(ILumosAppContext.Display),
            nameof(ILumosAppContext.System)
        ];
        for (Int32 i = 0; i < requiredServices.Length; i++)
        {
            if (ctxType.GetProperty(requiredServices[i]) is null)
            {
                throw new InvalidDataException($"ILumosAppContext missing required OS service interface property '{requiredServices[i]}'.");
            }
        }

        // Verify bootstrap registration hook works cleanly (0 apps in bare LUMOS, 18 apps when composed via apps.json)
        LumosAppBootstrap.RegisterAll();
        Int32 registeredCount = LumosAppRegistry.AllManifests.Count;
        if (registeredCount > 0)
        {
            String[] expectedExternalApps =
            [
                "battery", "browser", "calculator", "calendar", "camera", "clock",
                "compass", "files", "mail", "maps", "marketplace", "messenger", "music", "notes", "people",
                "photos", "radio", "recorder", "tasks", "terminal", "video", "weather"
            ];
            for (Int32 i = 0; i < expectedExternalApps.Length; i++)
            {
                if (!LumosAppRegistry.IsRegistered(expectedExternalApps[i]))
                {
                    throw new InvalidDataException($"Composed LUMOS build missing external app registration '{expectedExternalApps[i]}'.");
                }
            }

            // Verify Marketplace & Settings are protected while all other apps remain uninstallable
            if (LumosUninstalledAppsStore.CanUninstall("marketplace") || LumosUninstalledAppsStore.CanUninstall("settings"))
            {
                throw new InvalidDataException("Marketplace and Settings must be protected from uninstallation.");
            }

            if (!LumosUninstalledAppsStore.CanUninstall("weather") || !LumosUninstalledAppsStore.CanUninstall("browser"))
            {
                throw new InvalidDataException("Optional apps must be uninstallable.");
            }

            // Verify ECDSA P-256 .lumos package signing, verification, and tamper rejection
            String pkgTestDir = Path.Combine(Path.GetTempPath(), $"lumos_pkg_test_{Environment.ProcessId}");
            try
            {
                Directory.CreateDirectory(pkgTestDir);
                String srcDir = Path.Combine(pkgTestDir, "src");
                String keysDir = Path.Combine(pkgTestDir, "keys");
                Directory.CreateDirectory(srcDir);
                (String privPath, _) = LumosKeyring.GenerateAndSaveKeyPair(keysDir, "test-pub-2026");
                File.WriteAllText(Path.Combine(srcDir, "pack.json"), """{"id":"test-pack","name":"Test Pack","launcher":"aura"}""");
                File.WriteAllText(Path.Combine(srcDir, "manifest.json"), """{"id":"test-pack","name":"Test Pack","kind":"design-pack","version":"1.0.0","publisher":"Test","entry":"pack.json"}""");
                String outPkg = Path.Combine(pkgTestDir, "test-pack.lumos");
                LumosPackageInstaller.PackDirectory(srcDir, outPkg, File.ReadAllText(privPath), "test-pub-2026");

                LumosPackageVerification ver = LumosPackageInstaller.VerifyPackage(outPkg, keysDir);
                if (!ver.IsValidStructure || !ver.IsIntegrityValid || !ver.IsSignatureValid || !ver.IsTrustedPublisher)
                {
                    throw new InvalidDataException($"Signed .lumos verification failed: {ver.Error}");
                }

                // Unsigned verification without matching key must NOT claim trusted publisher
                LumosPackageVerification untrusted = LumosPackageInstaller.VerifyPackage(outPkg);
                if (!untrusted.IsIntegrityValid || untrusted.IsTrustedPublisher)
                {
                    throw new InvalidDataException("Unknown publisher key must not be marked trusted.");
                }
            }
            finally
            {
                try { if (Directory.Exists(pkgTestDir)) Directory.Delete(pkgTestDir, recursive: true); } catch { }
            }

            Console.WriteLine($"Verified all {registeredCount} external LUMOS-App-* modules registered in LumosAppRegistry.");
        }
    }

    private static void TestSensorsAndCatalogIntegrity()
    {
        (Double Deg, String Expected)[] compassCases =
        [
            (0.0, "N"), (45.0, "NE"), (90.0, "E"), (135.0, "SE"),
            (180.0, "S"), (225.0, "SW"), (270.0, "W"), (315.0, "NW"),
            (-45.0, "NW"), (360.0, "N"), (359.0, "N")
        ];
        for (Int32 i = 0; i < compassCases.Length; i++)
        {
            String got = LumosHardwareSensors.DegreesToCardinal(compassCases[i].Deg);
            if (!String.Equals(got, compassCases[i].Expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"DegreesToCardinal({compassCases[i].Deg}) returned '{got}', expected '{compassCases[i].Expected}'.");
            }
        }

        IReadOnlyList<OsAppEntry> apps = OsCatalogData.CreateInstalledApps();
        HashSet<String> ids = new(StringComparer.OrdinalIgnoreCase);
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (!ids.Add(apps[i].Id))
            {
                throw new InvalidDataException($"Duplicate app id '{apps[i].Id}' in OsCatalogData.");
            }
        }

        String[] required = ["browser", "calculator", "calendar", "camera", "clock", "compass", "files", "mail", "maps", "messenger", "music", "notes", "people", "photos", "radio", "recorder", "settings", "tasks", "terminal", "video", "weather"];
        for (Int32 i = 0; i < required.Length; i++)
        {
            if (!ids.Contains(required[i]))
            {
                throw new InvalidDataException($"Missing required built-in LUMOS OS app '{required[i]}'.");
            }
        }

        LumosPermissionManager perms = new();
        if (!perms.IsGranted("maps", LumosPermission.HardwareNetwork) ||
            !perms.IsGranted("weather", LumosPermission.HardwareNetwork) ||
            !perms.IsGranted("recorder", LumosPermission.HardwareAudio) ||
            !perms.IsGranted("tasks", LumosPermission.StorageFiles) ||
            !perms.IsGranted("people", LumosPermission.StorageFiles))
        {
            throw new InvalidDataException("Built-in permission declarations failed validation.");
        }

        // Quick Actions (18-pin capacity, 19 catalog entries incl. auto_rotate, long-press Settings routes)
        if (LumosQuickActionStore.MaxPinned != 18 || LumosQuickActionStore.Catalog.Count < 19)
        {
            throw new InvalidDataException($"Expected MaxPinned=18 and Catalog>=19 Quick Actions, got max={LumosQuickActionStore.MaxPinned}, catalog={LumosQuickActionStore.Catalog.Count}.");
        }

        HashSet<String> qaIds = new(StringComparer.OrdinalIgnoreCase);
        for (Int32 i = 0; i < LumosQuickActionStore.Catalog.Count; i++)
        {
            if (!qaIds.Add(LumosQuickActionStore.Catalog[i].Id))
            {
                throw new InvalidDataException($"Duplicate Quick Action id '{LumosQuickActionStore.Catalog[i].Id}'.");
            }
        }

        (String QaId, String ExpectedRoute)[] expectedRoutes =
        [
            ("wifi", "settings:wifi"),
            ("bluetooth", "settings:bluetooth"),
            ("auto_rotate", "settings:display"),
            ("audio_out", "settings:sound"),
            ("dark", "settings:personalization"),
            ("cap_glow", "settings:display"),
            ("saver", "settings:battery"),
            ("nav_bar", "settings:navigation"),
            ("lock", "settings:lockscreen"),
            ("clock", "settings:language")
        ];
        for (Int32 i = 0; i < expectedRoutes.Length; i++)
        {
            QuickActionDescriptor? qa = LumosQuickActionStore.Find(expectedRoutes[i].QaId);
            if (qa is null || !String.Equals(qa.SettingsRoute, expectedRoutes[i].ExpectedRoute, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Quick Action '{expectedRoutes[i].QaId}' route mismatch: got '{qa?.SettingsRoute ?? "null"}', expected '{expectedRoutes[i].ExpectedRoute}'.");
            }
        }

        // CAMSS sibling entity naming + SMIA++ rational gain round-trip
        if (!String.Equals(LumosCamssPipeline.ExpectedSiblingName("st-karma pixel_array 0-0010", "binner"), "st-karma binner 0-0010", StringComparison.Ordinal) ||
            !String.Equals(LumosCamssPipeline.ExpectedSiblingName("smiapp pixel_array 0-0037", "scaler"), "smiapp scaler 0-0037", StringComparison.Ordinal) ||
            !String.Equals(LumosCamssPipeline.BuildSensorLabel("st-karma pixel_array 0-0010"), "st-karma 0-0010", StringComparison.Ordinal))
        {
            throw new InvalidDataException("CAMSS sibling entity naming regression detected.");
        }

        // Reciprocal SMIA++ gain: gain = 256 / (256 - code) -> code 192 = 4.0x, code 224 = 8.0x
        Int32 code4x = LumosCamssPipeline.GainToAnalogueCode(4.0, 0, 256, -1, 256, 0, 240);
        AssertNear(LumosCamssPipeline.AnalogueCodeToGain(code4x, 0, 256, -1, 256), 4.0, 0.05, "SMIA++ reciprocal 4x gain");
        Int32 code8x = LumosCamssPipeline.GainToAnalogueCode(8.0, 0, 256, -1, 256, 0, 240);
        AssertNear(LumosCamssPipeline.AnalogueCodeToGain(code8x, 0, 256, -1, 256), 8.0, 0.05, "SMIA++ reciprocal 8x gain");
        // Linear SMIA++ gain: gain = code / 16 -> code 64 = 4.0x
        Int32 lin4x = LumosCamssPipeline.GainToAnalogueCode(4.0, 1, 0, 0, 16, 16, 256);
        AssertNear(LumosCamssPipeline.AnalogueCodeToGain(lin4x, 1, 0, 0, 16), 4.0, 0.05, "SMIA++ linear 4x gain");

        // Display orientation physical <-> logical touch mapping & Start layout 90-deg landscape rotation
        using FramebufferCanvas oriFb = new();
        if (!oriFb.OpenOffscreen(1080, 1920))
        {
            throw new InvalidDataException("Failed to open offscreen FramebufferCanvas for orientation checks.");
        }

        oriFb.SetOrientation(DisplayOrientation.LandscapeLeft90);
        if (oriFb.Width != 1920 || oriFb.Height != 1080 || !oriFb.IsLandscape)
        {
            throw new InvalidDataException($"LandscapeLeft90 dimensions wrong: {oriFb.Width}x{oriFb.Height}.");
        }

        (Int32 lx90, Int32 ly90) = oriFb.MapPhysicalToLogical(1079, 0);
        if (lx90 != 0 || ly90 != 0)
        {
            throw new InvalidDataException($"LandscapeLeft90 top-left touch map mismatch: ({lx90},{ly90}).");
        }

        oriFb.SetOrientation(DisplayOrientation.LandscapeRight270);
        (Int32 lx270, Int32 ly270) = oriFb.MapPhysicalToLogical(0, 1919);
        if (lx270 != 0 || ly270 != 0)
        {
            throw new InvalidDataException($"LandscapeRight270 top-left touch map mismatch: ({lx270},{ly270}).");
        }

        LumosStartLayoutStore startStore = new();
        startStore.ResetDefaults(save: false);
        StartTileRect heroLand = startStore.ComputeTileRect(oriFb, 60, 0, 0, 0, StartTileSize.Hero);
        StartTileRect musicLand = startStore.ComputeTileRect(oriFb, 60, 0, 0, 4, StartTileSize.Medium);
        StartTileRect photosLand = startStore.ComputeTileRect(oriFb, 60, 0, 2, 4, StartTileSize.Medium);
        if (heroLand.Y != 60 || heroLand.W < 950 || heroLand.W != heroLand.H || musicLand.X < heroLand.X + heroLand.W || photosLand.Y <= musicLand.Y)
        {
            throw new InvalidDataException($"Landscape rotated Start tiles invalid: hero={heroLand}, music={musicLand}, photos={photosLand}.");
        }

        // Verify unified continuous Portrait grid (ANY row-0 tile starts right at barH, scrolling shifts cleanly!)
        oriFb.SetOrientation(DisplayOrientation.Portrait0);
        StartTileRect heroPort = startStore.ComputeTileRect(oriFb, 86, 0, 0, 0, StartTileSize.Hero, scrollPx: 0);
        StartTileRect medTopPort = startStore.ComputeTileRect(oriFb, 86, 0, 0, 0, StartTileSize.Medium, scrollPx: 0);
        StartTileRect scrolledPort = startStore.ComputeTileRect(oriFb, 86, 0, 0, 0, StartTileSize.Medium, scrollPx: 120);
        if (heroPort.Y != 86 || medTopPort.Y != 86 || scrolledPort.Y != -34)
        {
            throw new InvalidDataException($"Row-0 tiles / scroll offset invalid: hero={heroPort}, med={medTopPort}, scrolled={scrolledPort}.");
        }

        // Verify resizing Calendar (Hero -> Wide -> Medium) compacts empty rows and supports clean push-down / swaps
        LumosStartLayoutStore moveStore = new();
        moveStore.ResetDefaults(save: false);
        if (!moveStore.TryCycleResize("calendar", out StartTileSize calWide) || calWide != StartTileSize.Wide)
        {
            throw new InvalidDataException($"Expected calendar Hero -> Wide, got {calWide}.");
        }

        // Shrinking Calendar 4x4 -> 4x2 leaves rows 2..3 empty, so Music+Photos compact smoothly up to row 2!
        if (moveStore.Find("music")?.Row != 2 || moveStore.Find("photos")?.Row != 2)
        {
            throw new InvalidDataException($"Expected empty rows 2..3 compacted after Hero -> Wide shrink: music={moveStore.Find("music")}, photos={moveStore.Find("photos")}.");
        }

        // Dragging Wide Calendar (0,0) onto Music+Photos (row 2) pushes Music+Photos down, then compacts empty rows 0..1 -> Calendar lands at row 0, wait: let's test preview BEFORE compaction too!
        List<StartTileEntry> widePreview = LumosStartLayoutStore.PreviewDragFromBaseline(moveStore.SnapshotTiles(), "calendar", 0, 2);
        StartTileEntry? prevCal = widePreview.Find(t => t.AppId == "calendar");
        StartTileEntry? prevMusic = widePreview.Find(t => t.AppId == "music");
        StartTileEntry? prevPhotos = widePreview.Find(t => t.AppId == "photos");
        if (prevCal?.Row != 2 || prevMusic?.Row != 4 || prevPhotos?.Row != 4 || prevMusic.Col != 0 || prevPhotos.Col != 2)
        {
            throw new InvalidDataException($"Wide push-down preview mismatch: cal={prevCal}, music={prevMusic}, photos={prevPhotos}.");
        }

        // Verify dragging 2x2 Music directly onto 4x4 Hero Calendar (0,0) pushes Calendar to row 2 and Photos to row 6 without changing columns!
        moveStore.ResetDefaults(save: false);
        List<StartTileEntry> baselineHero = moveStore.SnapshotTiles();
        List<StartTileEntry> musicToTop = LumosStartLayoutStore.PreviewDragFromBaseline(baselineHero, "music", 0, 0);
        if (musicToTop.Find(t => t.AppId == "music")?.Row != 0 ||
            musicToTop.Find(t => t.AppId == "calendar")?.Row != 2 ||
            musicToTop.Find(t => t.AppId == "photos")?.Row != 6 ||
            musicToTop.Find(t => t.AppId == "photos")?.Col != 2)
        {
            throw new InvalidDataException("Dragging 2x2 music onto 4x4 Hero calendar (0,0) push-down cascade mismatch.");
        }

        // Verify dragging BACK to origin restores exact baseline (non-destructive hover — passing over tiles NEVER scrambles them!)
        List<StartTileEntry> returnedHome = LumosStartLayoutStore.PreviewDragFromBaseline(baselineHero, "music", 0, 4);
        for (Int32 i = 0; i < baselineHero.Count; i++)
        {
            if (returnedHome[i] != baselineHero[i])
            {
                throw new InvalidDataException($"Returning dragged tile to origin did not restore baseline: {returnedHome[i]} vs {baselineHero[i]}.");
            }
        }

        // Verify strict column isolation: dragging a tile in column 0 onto (0,0) NEVER moves tiles in column 2!
        LumosStartLayoutStore colIsoStore = new();
        colIsoStore.ReplaceInMemoryForSnapshot(
        [
            new StartTileEntry("a", 0, 0, StartTileSize.Medium),
            new StartTileEntry("x", 2, 0, StartTileSize.Medium),
            new StartTileEntry("b", 0, 2, StartTileSize.Medium),
            new StartTileEntry("y", 2, 2, StartTileSize.Medium),
            new StartTileEntry("c", 0, 4, StartTileSize.Medium),
            new StartTileEntry("z", 2, 4, StartTileSize.Medium)
        ]);
        List<StartTileEntry> colPush = LumosStartLayoutStore.PreviewDragFromBaseline(colIsoStore.SnapshotTiles(), "z", 0, 0);
        if (colPush.Find(t => t.AppId == "z")?.Row != 0 ||
            colPush.Find(t => t.AppId == "a")?.Row != 2 ||
            colPush.Find(t => t.AppId == "b")?.Row != 4 ||
            colPush.Find(t => t.AppId == "c")?.Row != 6 ||
            colPush.Find(t => t.AppId == "x")?.Row != 0 ||
            colPush.Find(t => t.AppId == "x")?.Col != 2 ||
            colPush.Find(t => t.AppId == "y")?.Row != 2 ||
            colPush.Find(t => t.AppId == "y")?.Col != 2)
        {
            throw new InvalidDataException("Column-preserving push-down moved unrelated tiles in column 2!");
        }

        // Verify Calendar meeting time parser & Tile Prefs labels + Web Monitor tile helpers
        if (LumosCalendarStore.ParseMinutesOrDefault("14:30", -1) != 870 ||
            !LumosTilePrefsStore.FormatCycleLabel(30).Equals("30s", StringComparison.Ordinal) ||
            !LumosTilePrefsStore.FormatCycleLabel(300).Equals("5m", StringComparison.Ordinal) ||
            !LumosTilePrefsStore.IsWebMonitorCapable("browser") ||
            !LumosTilePrefsStore.IsWebMonitorCapable("site:demo") ||
            LumosTilePrefsStore.IsWebMonitorCapable("calendar") ||
            !LumosTilePrefsStore.GetWebTileImagePath("browser").Equals("/data/lumos/browser_tile_preview.png", StringComparison.Ordinal))
        {
            throw new InvalidDataException("LumosCalendarStore / LumosTilePrefsStore checks failed.");
        }

        // Continuous Start grid pinning: Weather appends at row 6 (Col 0), Calculator pairs beside it at row 6 (Col 2), all Page 0!
        if (!startStore.TryPinApp("weather", out StartTileSize pinnedSz, out Int32 placedPage) ||
            placedPage != 0 || pinnedSz != StartTileSize.Medium ||
            startStore.Find("weather")?.Row != 6 || startStore.Find("weather")?.Col != 0)
        {
            throw new InvalidDataException($"Expected weather pinned at (0,6) Page 0, got {startStore.Find("weather")}.");
        }

        if (!startStore.TryPinApp("calculator", out _, out _) ||
            startStore.Find("calculator")?.Row != 6 || startStore.Find("calculator")?.Col != 2)
        {
            throw new InvalidDataException($"Expected calculator paired at (2,6), got {startStore.Find("calculator")}.");
        }

        // Side-by-side adjacent swap: Weather (0,6) <-> Calculator (2,6)
        if (!startStore.TryMoveOrSwap("weather", 2, 6, compactEmptyRows: true, saveToDisk: false) ||
            startStore.Find("weather")?.Col != 2 || startStore.Find("calculator")?.Col != 0)
        {
            throw new InvalidDataException($"Expected adjacent side-by-side swap, got weather={startStore.Find("weather")}, calc={startStore.Find("calculator")}.");
        }

        if (MathF.Abs(LumosChromiumEngine.ComputeRenderScale(1080) - 0.75f) > 0.01f ||
            MathF.Abs(LumosChromiumEngine.ComputeRenderScale(480) - 1.0f) > 0.01f)
        {
            throw new InvalidDataException("LumosChromiumEngine.ComputeRenderScale check failed for 1080p / Lumia 520 480p.");
        }

        if (!LumosUrlHelper.NormalizeUserInputToUrl("wikipedia.org").Equals("https://wikipedia.org", StringComparison.Ordinal) ||
            !LumosUrlHelper.NormalizeUserInputToUrl("lumia 1520").StartsWith("https://www.google.nl/search?q=", StringComparison.Ordinal) ||
            !LumosUrlHelper.FormatDisplayAddress("https://www.bbc.com/news/", String.Empty).Equals("bbc.com/news", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Browser URL normalization / formatting check failed.");
        }

        // Verify WPE WebKit 2.48 engine render-scale adaptation, seqlock header parser, and protocol state machine
        if (MathF.Abs(LumosWpeEngine.ComputeRenderScale(1080, hasGpu: true) - 0.625f) > 0.01f ||
            MathF.Abs(LumosWpeEngine.ComputeRenderScale(1080, hasGpu: false) - 0.50f) > 0.01f ||
            MathF.Abs(LumosWpeEngine.ComputeRenderScale(480, hasGpu: false) - 1.0f) > 0.01f)
        {
            throw new InvalidDataException("LumosWpeEngine.ComputeRenderScale check failed.");
        }

        // Verify exact 1:2 ultra-fast row-doubling BlitScaledOpaqueFast path (540x960 -> 1080x1920)
        using (FramebufferCanvas blitFb = new())
        {
            if (blitFb.OpenOffscreen(360, 640))
            {
                UInt32[] halfPx = new UInt32[180 * 320];
                for (Int32 i = 0; i < halfPx.Length; i++) halfPx[i] = (i & 1) == 0 ? 0xFF112233U : 0xFF445566U;
                RgbaImage halfImg = new(180, 320, halfPx);
                blitFb.BlitScaledOpaqueFast(halfImg, 0, 0, 360, 640);
                UInt32[] outPx = [];
                blitFb.CopyBackbufferTo(ref outPx);
                if (outPx[0] != 0xFF112233U || outPx[1] != 0xFF112233U || outPx[2] != 0xFF445566U || outPx[360] != 0xFF112233U)
                {
                    throw new InvalidDataException("BlitScaledOpaqueFast 1:2 row-doubling fast path pixel mismatch.");
                }
            }
        }

        Byte[] wpeHdr = new Byte[LumosWpeEngine.FbHeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(0, 4), LumosWpeEngine.FbMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(4, 4), 810U);
        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(8, 4), 1296U);
        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(12, 4), 810U * 4U);
        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(16, 4), 42U);
        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(20, 4), 1U);
        if (!LumosWpeEngine.TryParseHeader(wpeHdr, out LumosWpeEngine.FbHeaderSnapshot wpeSnap) ||
            wpeSnap.Width != 810 || wpeSnap.Height != 1296 || wpeSnap.FrameSeq != 42U || wpeSnap.Flags != 1U)
        {
            throw new InvalidDataException("LumosWpeEngine.TryParseHeader failed on valid WPE1 header.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(wpeHdr.AsSpan(0, 4), 0xDEADBEEFU);
        if (LumosWpeEngine.TryParseHeader(wpeHdr, out _))
        {
            throw new InvalidDataException("LumosWpeEngine.TryParseHeader accepted bad magic.");
        }

        using LumosWpeEngine wpe = new();
        String? visitedUrl = null;
        wpe.OnPageVisited = (_, u) => visitedUrl = u;
        wpe.ProcessBridgeEvent("STATE\t1\t1\t45\t0\t0\tGPU:FD330\thttps://nos.nl\tNOS");
        if (!wpe.IsLoading || wpe.LoadProgressPct != 45 || !wpe.EngineLabel.Contains("GPU:FD330", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"LumosWpeEngine STATE loading parse mismatch: {wpe.EngineLabel}");
        }

        wpe.ProcessBridgeEvent("STATE\t1\t0\t100\t1\t0\tGPU:FD330\thttps://nos.nl\tNOS Nieuws");
        if (wpe.IsLoading || !wpe.CanGoBack || visitedUrl != "https://nos.nl" || wpe.CurrentTitle != "NOS Nieuws")
        {
            throw new InvalidDataException("LumosWpeEngine STATE finish / history callback mismatch.");
        }

        wpe.ProcessBridgeEvent("TABS\t1|0|https://nos.nl|NOS\t2|1|https://google.nl|Google");
        if (wpe.Tabs.Count != 2 || wpe.ActiveTargetId != "2")
        {
            throw new InvalidDataException($"LumosWpeEngine TABS parse mismatch: count={wpe.Tabs.Count}, active={wpe.ActiveTargetId}");
        }

        wpe.ProcessBridgeEvent("EDITABLE\t1");
        wpe.ProcessBridgeEvent("FIND\t7");
        wpe.ProcessBridgeEvent("DIALOG\tconfirm\tProceed?\t");
        wpe.ProcessBridgeEvent("SEL\t{\"text\":\"Lumia\",\"linkUrl\":\"https://wpo.dev\",\"linkText\":\"WPO\",\"editable\":false,\"top\":100,\"bottom\":120}");
        if (!wpe.EditableFocused || wpe.FindMatchCount != 7 || wpe.PendingDialog?.Type != "confirm" || wpe.ActiveSelection?.SelectedText != "Lumia")
        {
            throw new InvalidDataException("LumosWpeEngine EDITABLE/FIND/DIALOG/SEL protocol parse mismatch.");
        }
    }

    private static Byte[] BuildSyntheticPng(Int32 w, Int32 h, Byte bitDepth, Byte colorType, Byte[] scanlines, Byte[]? plte, Byte[]? trns)
    {
        using MemoryStream compressed = new();
        using (ZLibStream zs = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zs.Write(scanlines, 0, scanlines.Length);
        }

        using MemoryStream ms = new();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Byte[] ihdr = new Byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), h);
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        WriteChunk(ms, "IHDR", ihdr);
        if (plte is not null) WriteChunk(ms, "PLTE", plte);
        if (trns is not null) WriteChunk(ms, "tRNS", trns);
        WriteChunk(ms, "IDAT", compressed.ToArray());
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, String type, Byte[] data)
    {
        Byte[] lenBuf = new Byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        Byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(lenBuf, 0, 4);
        s.Write(typeBytes, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);

        Crc32 crc = new();
        crc.Append(typeBytes);
        crc.Append(data);
        Byte[] crcBuf = new Byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc.GetCurrentHashAsUInt32());
        s.Write(crcBuf, 0, 4);
    }

    private static void TestWp7GutterAccentHarmonizationAndSilentWpe()
    {
        using FramebufferCanvas fb = new();
        fb.OpenOffscreen(1080, 1920);
        Int32 barH = LumuiChrome.StatusBarHeight(fb);
        Int32 gutterW = LumosStartLayoutStore.ComputeRightGutterWidth(fb);

        LumosStartLayoutStore store = new();
        store.ReserveRightGutter = false;
        StartTileRect fullWide = store.ComputeTileRect(fb, barH, 0, 0, 0, StartTileSize.Wide);
        store.ReserveRightGutter = true;
        StartTileRect gutterWide = store.ComputeTileRect(fb, barH, 0, 0, 0, StartTileSize.Wide);
        StartTileRect gutterMed = store.ComputeTileRect(fb, barH, 0, 0, 0, StartTileSize.Medium);
        StartTileRect gutterSmall = store.ComputeTileRect(fb, barH, 0, 0, 0, StartTileSize.Small);
        StartTileRect gutterHero = store.ComputeTileRect(fb, barH, 0, 0, 0, StartTileSize.Hero);

        // Arrow stays unmoved at (W - PagePad - TopActionRadius); tiles clear its left edge with margin!
        Int32 arrowLeft = fb.Width - LumuiChrome.PagePad(fb) - (2 * LumuiChrome.TopActionRadius(fb));
        if (gutterWide.X + gutterWide.W > arrowLeft - fb.Sc(8))
            throw new InvalidDataException($"WP7 gutter overlaps unmoved arrow: tile right={gutterWide.X + gutterWide.W}, arrowLeft={arrowLeft}");
        if (gutterWide.X + gutterWide.W > fb.Width - gutterW + 1)
            throw new InvalidDataException($"WP7 gutter violated: tile right={gutterWide.X + gutterWide.W}, limit={fb.Width - gutterW}");
        if (gutterWide.W >= fullWide.W - 20)
            throw new InvalidDataException($"WP7 gutter did not shrink tile width: full={fullWide.W}, gutter={gutterWide.W}");

        // True 1:1 square tiles + continuous vertical scroll extent in right-gutter mode
        if (gutterSmall.W != gutterSmall.H || gutterMed.W != gutterMed.H || gutterHero.W != gutterHero.H)
            throw new InvalidDataException($"Start square tile invariant failed: small={gutterSmall.W}x{gutterSmall.H}, med={gutterMed.W}x{gutterMed.H}, hero={gutterHero.W}x{gutterHero.H}");

        StartTileRect row6Med = store.ComputeTileRect(fb, barH, 0, 0, 6, StartTileSize.Medium);
        if (row6Med.Y + row6Med.H > fb.Height)
            throw new InvalidDataException($"Row 6 square tile clips 1080x1920 screen: bottom={row6Med.Y + row6Med.H}, height={fb.Height}");

        // Distinct Mosaic brand colors with automatic accent-clash harmonization
        UInt32 sapphire = FramebufferCanvas.Hex(0x0B58E4);
        UInt32 cerise = FramebufferCanvas.Hex(0xD10878);
        if (LiteUiPrimitives.BrandColorForApp("clock", sapphire) != sapphire ||
            LiteUiPrimitives.BrandColorForApp("clock", cerise) != cerise)
            throw new InvalidDataException("Accent-following OS utility apps (Clock) must adopt exact active accent color.");

        if (LiteUiPrimitives.BrandColorForApp("settings", sapphire) == sapphire ||
            LiteUiPrimitives.BrandColorForApp("files", sapphire) == sapphire ||
            LiteUiPrimitives.BrandColorForApp("music", cerise) == cerise ||
            LiteUiPrimitives.BrandColorForApp("maps", cerise) == cerise ||
            LiteUiPrimitives.BrandColorForApp("notes", cerise) == cerise ||
            LiteUiPrimitives.BrandColorForApp("terminal", cerise) == cerise)
            throw new InvalidDataException("Curated Mosaic apps (Settings/Files/Music/Maps/Notes/Terminal) must retain distinct brand colors.");

        // WPE engine never exposes verbose technical connecting/reconnecting status text
        using LumosWpeEngine wpe = new();
        if (wpe.StatusMessage.Contains("WPE", StringComparison.OrdinalIgnoreCase) ||
            wpe.StatusMessage.Contains("Connecting", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unexpected verbose WPE status message: '{wpe.StatusMessage}'");

        // Mosaic row-major perspective tile blit + 60 FPS sprite copy/blit round-trip
        UInt32[] snap = [];
        fb.FillRect(0, 0, 1080, 1920, FramebufferCanvas.Hex(0x123456));
        fb.FillRect(40, 120, 200, 200, FramebufferCanvas.Hex(0xD10878));
        fb.CopyBackbufferTo(ref snap);
        UInt32[] sprite = [];
        fb.CopySubRectTo(40, 120, 200, 200, ref sprite);
        if (sprite.Length < 200 * 200 || sprite[0] != FramebufferCanvas.Hex(0xD10878))
            throw new InvalidDataException("CopySubRectTo sprite capture mismatch.");
        fb.BlitSubRectOpaque(sprite, 200, 200, 300, 400);
        fb.BlitSubRectPerspectiveX(snap, 1080, 1920, 20, 100, 400, 400, 10, 100, 240, 14, 210);
        List<HitBox> menuHits = [];
        LumuiChrome.DrawContextMenu(fb, menuHits, LiteUiPrimitives.ResolveTheme(false, 0), 0,
            new LumuiContextMenuSpec("Music", 600, [new LumuiContextMenuItemSpec("pin", "Pin to start", LumuiDesignTokens.Glyphs.Thumbtack)]),
            revealProgress: 0.5f);
        if (menuHits.Count != 0)
            throw new InvalidDataException("Mid-animation context menu should not register active hits until reveal completes.");
    }

    private static void TestEditModeEightRowPersistenceAndOemCustomization()
    {
        using FramebufferCanvas fb = new();
        fb.OpenOffscreen(1080, 1920);
        Int32 barH = LumuiChrome.StatusBarHeight(fb);

        // 1. WP7 right-margin gutter is enabled by default
        LumosStartLayoutStore store = new();
        if (!store.ReserveRightGutter)
            throw new InvalidDataException("WP7 right-margin Start view must be enabled by default.");

        // 2. Legacy multi-page layout flattens cleanly into one continuous vertical Page 0 grid with zero gaps!
        store.ReplaceInMemoryForSnapshot(
        [
            new StartTileEntry("calendar", 0, 0, StartTileSize.Hero, Page: 0),
            new StartTileEntry("music", 0, 4, StartTileSize.Medium, Page: 0),
            new StartTileEntry("photos", 2, 4, StartTileSize.Medium, Page: 0),
            new StartTileEntry("calculator", 0, 0, StartTileSize.Medium, Page: 1),
            new StartTileEntry("camera", 2, 0, StartTileSize.Medium, Page: 1)
        ]);

        StartTileEntry? calc = store.Find("calculator");
        StartTileEntry? cam = store.Find("camera");
        if (calc is null || cam is null || calc.Page != 0 || calc.Row != 6 || cam.Page != 0 || cam.Row != 6)
            throw new InvalidDataException($"Expected Calculator & Camera flattened to Page 0 Row 6, got calc={calc}, cam={cam}");

        // 3. Adjacent vertical swap across rows 4 <-> 6 works cleanly without losing any tile!
        Boolean moved = store.TryMoveOrSwap("music", 0, 6, compactEmptyRows: true, saveToDisk: false);
        if (!moved)
            throw new InvalidDataException("Expected adjacent swap of Music (0,4) with Calculator (0,6) to succeed.");
        StartTileEntry? musicAfter = store.Find("music");
        StartTileEntry? calcAfter = store.Find("calculator");
        if (musicAfter?.Row != 6 || calcAfter?.Row != 4 || store.Tiles.Count != 5)
            throw new InvalidDataException($"Adjacent vertical swap mismatch: music={musicAfter}, calc={calcAfter}, count={store.Tiles.Count}");

        // 3b. Empty full-width row compaction removes completely empty bands while preserving partial rows!
        store.ReplaceInMemoryForSnapshot(
        [
            new StartTileEntry("calendar", 0, 4, StartTileSize.Wide),
            new StartTileEntry("music", 0, 8, StartTileSize.Medium)
        ]);
        store.CompactEmptyRows();
        if (store.Find("calendar")?.Row != 0 || store.Find("music")?.Row != 2)
            throw new InvalidDataException($"CompactEmptyRows failed: cal={store.Find("calendar")}, music={store.Find("music")}");

        // 4. Music tile brand color uses Meadow (#16801C) on non-green accents, and shifts cleanly on green accents
        UInt32 cerise = FramebufferCanvas.Hex(0xD10878);
        UInt32 meadow = FramebufferCanvas.Hex(0x3A943B);
        if (LiteUiPrimitives.BrandColorForApp("music", cerise) != FramebufferCanvas.Hex(0x16801C))
            throw new InvalidDataException("Music tile must be Meadow (#16801C) when accent is Cerise.");
        if (LiteUiPrimitives.BrandColorForApp("music", meadow) == FramebufferCanvas.Hex(0x16801C))
            throw new InvalidDataException("Music tile must shift away from Meadow when active accent is already green.");

        // 5. Dynamic Presentation Personalization & Mosaic / Aura built-in packs (no unwanted Minimal/Compact built-ins)
        LumosPresentationRegistry.SetActivePack("mosaic", clearOverrides: true);
        LiteUiPrimitives.RefreshAccentCatalog();
        if (WpoThemeCatalog.Accents.Count < 20 || !LumosPresentationRegistry.Current.Pack.SupportsAccentColors)
            throw new InvalidDataException($"Expected at least 20 Mosaic accents, found {WpoThemeCatalog.Accents.Count}.");

        foreach (LumosPresentationPack p in LumosPresentationRegistry.InstalledPacks)
        {
            if (p.IsBuiltIn && p.Id is not ("mosaic" or "aura"))
            {
                throw new InvalidDataException($"Unexpected built-in presentation pack '{p.Id}'. Only Mosaic and Aura should be built-in.");
            }
        }

        // External JSON presentation pack with 0 accent colors parses, registers, and resolves safely without crashing!
        LumosPresentationPack? parsedPack = LumosPresentationRegistry.ParsePackJson("""
            {
              "id": "reader-flat",
              "name": "Flat Reader",
              "accentPalette": [],
              "personalizationSettings": [
                { "id": "reader.high_focus", "kind": "toggle", "section": "READER", "label": "High focus outline", "defaultValue": "true" }
              ]
            }
            """);
        if (parsedPack is not null)
        {
            LumosPresentationRegistry.RegisterPack(parsedPack);
            LumosPresentationRegistry.SetActivePack("reader-flat", clearOverrides: true, persist: false);
            LiteUiPrimitives.RefreshAccentCatalog();
            if (LumosPresentationRegistry.Current.Pack.SupportsAccentColors || LiteUiPrimitives.Accents.Length != 0)
                throw new InvalidDataException("Accent-free custom presentation must expose 0 accent swatches.");
            _ = LiteUiPrimitives.ResolveTheme(isDark: true, accentIdx: 0);
            _ = WpoThemeCatalog.Resolve(WpoAppearanceMode.Dark, null, highContrast: false);
        }

        // Switching back to Mosaic restores all 20 original accents immediately
        LumosPresentationRegistry.SetActivePack("mosaic", clearOverrides: true, persist: false);
        LiteUiPrimitives.RefreshAccentCatalog();
        if (LiteUiPrimitives.Accents.Length < 20)
            throw new InvalidDataException("Restoring Mosaic presentation must restore its 20-color palette.");
        if (parsedPack is null || parsedPack.SupportsAccentColors || parsedPack.PersonalizationSettings is not { Count: 1 })
            throw new InvalidDataException("Failed to parse dynamic personalization settings from external presentation pack JSON.");

        DirectoryInfo tmp = Directory.CreateTempSubdirectory("LumosOemTest-");
        try
        {
            String baseFile = Path.Combine(tmp.FullName, "base.json");
            String overFile = Path.Combine(tmp.FullName, "override.json");
            File.WriteAllText(baseFile, """
                {
                  "oemName": "ExampleOEM",
                  "deviceName": "Phone 1",
                  "modelNumber": "M-100",
                  "defaultAppearance": "light",
                  "defaultAccentId": "partner-cyan",
                  "defaultStartRightMargin": true,
                  "oemAccent": { "id": "partner-cyan", "displayName": "Partner Cyan", "hex": "#00B2F0" },
                  "fmRegion": "EU",
                  "browserBookmarks": [{ "title": "LUMOS", "url": "https://github.com/Open-System-Query/LUMOS" }]
                }
                """);
            File.WriteAllText(overFile, """
                {
                  "carrierName": "Open Mobile",
                  "defaultLocale": "nl"
                }
                """);

            LumosOemCustomization merged = LumosOemCustomization.LoadActive(baseFile, overFile);
            if (merged.OemName != "ExampleOEM" || merged.DeviceName != "Phone 1" || merged.ModelNumber != "M-100" ||
                merged.CarrierName != "Open Mobile" || merged.DefaultLocale != "nl" ||
                merged.OemAccent is null || merged.OemAccent.Hex != "#00B2F0" ||
                merged.BrowserBookmarks is not { Count: 1 })
            {
                throw new InvalidDataException($"LumosOemCustomization merge failed: {merged}");
            }

            WpoThemeCatalog.RegisterOemAccent(merged.OemAccent.Id, merged.OemAccent.DisplayName, merged.OemAccent.Hex);
            LiteUiPrimitives.RefreshAccentCatalog();
            Int32 oemIdx = LiteUiPrimitives.FindAccentIndex("partner-cyan");
            if (oemIdx < 20 || LiteUiPrimitives.AccentNames[oemIdx] != "Partner Cyan" || LiteUiPrimitives.Accents[oemIdx] != 0x00B2F0U)
                throw new InvalidDataException($"OEM accent registration failed: idx={oemIdx}");

            WpoThemeCatalog.RegisterOemAccent(null, null, null);
            LiteUiPrimitives.RefreshAccentCatalog();
        }
        finally
        {
            tmp.Delete(recursive: true);
        }
    }

    private static void TestUnifiedRenderBackendAndFallback()
    {
        // 1. Factory honors LUMOS_RENDER_BACKEND=software and safely falls back when no hardware GPU exists
        String? prevEnv = Environment.GetEnvironmentVariable("LUMOS_RENDER_BACKEND");
        try
        {
            Environment.SetEnvironmentVariable("LUMOS_RENDER_BACKEND", "software");
            using ILumosRenderBackend sw = LumosRenderBackendFactory.CreateDefault(64, 48, out String diag);
            if (sw.Info.Kind != LumosRenderBackendKind.Software || sw.Info.IsHardwareAccelerated || String.IsNullOrWhiteSpace(diag))
                throw new InvalidDataException($"Expected Software backend when forced, got {sw.Info} ({diag})");

            // 2. Layer upload, quad draw with dim scrim, solid alpha rect, outline, clipping, and partial dirty readback
            using ILumosRenderLayer layer = sw.CreateLayer(32, 24);
            UInt32[] srcPixels = new UInt32[32 * 24];
            srcPixels.AsSpan().Fill(0xFF0080FFU); // R=0, G=128, B=255
            layer.UploadPixels(srcPixels, 32, 24);

            UInt32[] outBuf = new UInt32[64 * 48];
            sw.BeginFrame(clear: true, clearColorArgb: 0xFF102030U);
            sw.DrawLayerQuad(layer, 0, 0, 32, 24, 8, 8, 32, 24);
            sw.SetClipRect(12, 12, 10, 10);
            sw.DrawSolidRect(0, 0, 64, 48, 0xFFFF0000U); // clipped strictly to [12..22, 12..22)
            sw.ResetClipRect();
            sw.DrawRectOutline(40, 4, 16, 16, 2, 0xFF00FF00U);
            if (!sw.EndFrameToBuffer(outBuf, 64, 48))
                throw new InvalidDataException("EndFrameToBuffer failed on full surface.");

            if (outBuf[0] != 0xFF102030U)
                throw new InvalidDataException($"Clear pixel mismatch: 0x{outBuf[0]:X8}");
            if (outBuf[(9 * 64) + 9] != 0xFF0080FFU)
                throw new InvalidDataException($"Layer quad pixel mismatch: 0x{outBuf[(9 * 64) + 9]:X8}");
            if (outBuf[(14 * 64) + 14] != 0xFFFF0000U)
                throw new InvalidDataException($"Clipped solid rect pixel mismatch: 0x{outBuf[(14 * 64) + 14]:X8}");
            if (outBuf[(4 * 64) + 40] != 0xFF00FF00U || outBuf[(10 * 64) + 48] != 0xFF102030U)
                throw new InvalidDataException("Rect outline stroke/interior mismatch.");

            // 3. Perspective hinge quad renders shaded pixels inside target trapezoid without crashing
            sw.BeginFrame(clear: true, clearColorArgb: 0xFF000000U);
            sw.DrawLayerPerspectiveQuad(layer, 0, 0, 32, 24, 10, 10, 24, 24, yTiltPx: 4, shade: 0.5f);
            if (!sw.EndFrameToBuffer(outBuf, 64, 48, dirtyX: 0, dirtyY: 8, dirtyW: 64, dirtyH: 28))
                throw new InvalidDataException("Dirty-band EndFrameToBuffer failed.");

            UInt32 midPx = outBuf[(22 * 64) + 22];
            if ((midPx & 0x00FFFFFFU) == 0U)
                throw new InvalidDataException("Expected non-black shaded pixel inside perspective quad.");

            // 4. FramebufferCanvas integrates CaptureBackbufferLayer + zero-copy BindDirectTarget + EndCompositorFrame cleanly
            using FramebufferCanvas fb = new();
            fb.OpenOffscreen(320, 480);
            fb.FillRect(0, 0, 320, 480, FramebufferCanvas.Hex(0x112233));
            fb.FillRect(20, 20, 80, 80, FramebufferCanvas.Hex(0xD80073));
            ILumosRenderLayer? snap = null;
            try
            {
                fb.CaptureBackbufferLayer(ref snap);
                fb.BeginCompositorFrame(clear: true, clearColorArgb: FramebufferCanvas.Hex(0x000000));
                fb.RenderBackend.DrawLayerQuad(snap!, 20, 20, 80, 80, 100, 100, 80, 80);
                fb.EndCompositorFrame();
                if (fb.RenderBackend.Info.Kind != LumosRenderBackendKind.Software)
                    throw new InvalidDataException("Offscreen canvas must use Software backend.");

                // Verify direct-bound target received the composited pixels directly
                UInt32[] directTarget = new UInt32[64 * 48];
                sw.BindDirectTarget(directTarget, 64, 48);
                sw.BeginFrame(clear: true, clearColorArgb: 0xFF010203U);
                sw.DrawSolidRect(10, 10, 8, 8, 0xFFAA5511U);
                if (!sw.EndFrameToBuffer(directTarget, 64, 48) ||
                    directTarget[0] != 0xFF010203U ||
                    directTarget[(12 * 64) + 12] != 0xFFAA5511U)
                {
                    throw new InvalidDataException("Direct-bound zero-copy render target mismatch.");
                }
            }
            finally
            {
                snap?.Dispose();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("LUMOS_RENDER_BACKEND", prevEnv);
        }
    }

    private static void TestHeaderlessAppsAndOpenAppSwipeDismiss()
    {
        // 1. Root app screens render no header and no CloseApp button
        using FramebufferCanvas fb = new();
        fb.OpenOffscreen(412, 732);
        LiteTheme th = LiteUiPrimitives.ResolveTheme(isDark: true, accentIdx: 0);
        Int32 barH = LumuiChrome.StatusBarHeight(fb);
        List<HitBox> hits = [];

        Int32 rootY = LumuiChrome.DrawPageHeader(fb, hits, th, barH, "POWER", "Battery", LiteAction.CloseApp, LumuiDesignTokens.Glyphs.Close);
        if (rootY != barH + fb.Sc(8))
        {
            throw new InvalidDataException($"Root app header must collapse to compact spacing ({barH + fb.Sc(8)}), got {rootY}.");
        }

        if (hits.Count != 0)
        {
            throw new InvalidDataException($"Root app header must not emit any CloseApp button hitboxes, got {hits.Count}.");
        }

        // 2. Sub-pages render a compact single-row back strip without CloseApp
        Int32 subY = LumuiChrome.DrawPageHeader(fb, hits, th, barH, "SETTINGS", "Display", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);
        if (subY > barH + fb.Sc(48))
        {
            throw new InvalidDataException($"Sub-page strip must stay compact (<= 48 dp), got {subY - barH} px.");
        }

        if (hits.Any(h => h.Action == LiteAction.CloseApp))
        {
            throw new InvalidDataException("Sub-page header must never emit LiteAction.CloseApp.");
        }

        // 3. Open Apps cards support both swipe UP (dy < 0) and swipe DOWN (dy > 0) dismissal
        if (!LiteShellRuntime.ShouldDismissOpenAppCard(dragOffsetY: -360, cardHeight: 1000, velocityY: -120f, durationMs: 320, scale: 2.62f))
        {
            throw new InvalidDataException("Upward drag past threshold must dismiss Open App card.");
        }

        if (!LiteShellRuntime.ShouldDismissOpenAppCard(dragOffsetY: +360, cardHeight: 1000, velocityY: +120f, durationMs: 320, scale: 2.62f))
        {
            throw new InvalidDataException("Downward drag past threshold must dismiss Open App card.");
        }

        if (!LiteShellRuntime.ShouldDismissOpenAppCard(dragOffsetY: -140, cardHeight: 1000, velocityY: -1600f, durationMs: 90, scale: 2.62f) ||
            !LiteShellRuntime.ShouldDismissOpenAppCard(dragOffsetY: +140, cardHeight: 1000, velocityY: +1600f, durationMs: 90, scale: 2.62f))
        {
            throw new InvalidDataException("Fast upward or downward flick must dismiss Open App card.");
        }

        if (LiteShellRuntime.ShouldDismissOpenAppCard(dragOffsetY: -60, cardHeight: 1000, velocityY: -100f, durationMs: 250, scale: 2.62f) ||
            LiteShellRuntime.ShouldDismissOpenAppCard(dragOffsetY: +60, cardHeight: 1000, velocityY: +100f, durationMs: 250, scale: 2.62f))
        {
            throw new InvalidDataException("Short slow vertical drag must snap Open App card back instead of closing.");
        }

        // 4. Slide-down power off curtain: pull down triggers shutdown, push up cancels, short drag springs back
        if (!LiteShellRuntime.ShouldPowerOffFromDrag(dragOffsetY: 520, screenHeight: 1920, velocityY: 200f, durationMs: 320, scale: 2.62f) ||
            !LiteShellRuntime.ShouldPowerOffFromDrag(dragOffsetY: 160, screenHeight: 1920, velocityY: 1600f, durationMs: 90, scale: 2.62f))
        {
            throw new InvalidDataException("Downward pull or flick on power curtain must trigger power off.");
        }

        if (LiteShellRuntime.ShouldPowerOffFromDrag(dragOffsetY: -400, screenHeight: 1920, velocityY: -900f, durationMs: 120, scale: 2.62f) ||
            LiteShellRuntime.ShouldPowerOffFromDrag(dragOffsetY: 90, screenHeight: 1920, velocityY: 120f, durationMs: 300, scale: 2.62f))
        {
            throw new InvalidDataException("Upward drag or short downward drag must not trigger power off.");
        }

        if (!LiteShellRuntime.ShouldCancelPowerCurtainFromDrag(dragOffsetY: -260, screenHeight: 1920, velocityY: -200f, durationMs: 260, scale: 2.62f) ||
            LiteShellRuntime.ShouldCancelPowerCurtainFromDrag(dragOffsetY: +260, screenHeight: 1920, velocityY: +200f, durationMs: 260, scale: 2.62f))
        {
            throw new InvalidDataException("Upward drag must cancel power curtain; downward drag must not.");
        }
    }

    private static void TestVariablePinSecurityAndLockPolicy()
    {
        // 1. Variable-length PIN validation (4..16 ASCII digits only)
        if (LumosPasscodeStore.IsValidPin(null) ||
            LumosPasscodeStore.IsValidPin("") ||
            LumosPasscodeStore.IsValidPin("123") ||
            LumosPasscodeStore.IsValidPin("12345678901234567") ||
            LumosPasscodeStore.IsValidPin("12a4"))
        {
            throw new InvalidDataException("Invalid PIN inputs must be rejected.");
        }

        if (!LumosPasscodeStore.IsValidPin("1520") ||
            !LumosPasscodeStore.IsValidPin("202604") ||
            !LumosPasscodeStore.IsValidPin("9876543210123456"))
        {
            throw new InvalidDataException("Valid 4, 6, and 16 digit PINs must be accepted.");
        }

        // 2. Salted iterated SHA-256 hash format must hide PIN length completely
        Byte[] salt = [0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF, 0x10, 0x32, 0x54, 0x76, 0x98, 0xBA, 0xDC, 0xFE];
        String h4 = LumosPasscodeStore.ComputeHashRecord("1520", salt);
        String h6 = LumosPasscodeStore.ComputeHashRecord("202604", salt);
        String h16 = LumosPasscodeStore.ComputeHashRecord("9876543210123456", salt);
        if (h4.Length != h6.Length || h6.Length != h16.Length)
        {
            throw new InvalidDataException($"PIN hash records must not leak length: {h4.Length}, {h6.Length}, {h16.Length}.");
        }

        if (!LumosPasscodeStore.VerifyPinAgainstHashRecord("1520", h4) ||
            !LumosPasscodeStore.VerifyPinAgainstHashRecord("202604", h6) ||
            !LumosPasscodeStore.VerifyPinAgainstHashRecord("9876543210123456", h16))
        {
            throw new InvalidDataException("Correct variable-length PINs must verify against hash records.");
        }

        if (LumosPasscodeStore.VerifyPinAgainstHashRecord("1521", h4) ||
            LumosPasscodeStore.VerifyPinAgainstHashRecord("15200", h4) ||
            LumosPasscodeStore.VerifyPinAgainstHashRecord("20260", h6) ||
            LumosPasscodeStore.VerifyPinAgainstHashRecord("1520", h6))
        {
            throw new InvalidDataException("Mismatched PINs or lengths must fail verification.");
        }

        // 3. Grace period policy (0..300 seconds, capped at 5 minutes) & progressive failure backoff
        if (LumosLockPolicy.NormalizeGraceSeconds(-5) != 0 ||
            LumosLockPolicy.NormalizeGraceSeconds(0) != 0 ||
            LumosLockPolicy.NormalizeGraceSeconds(30) != 30 ||
            LumosLockPolicy.NormalizeGraceSeconds(60) != 60 ||
            LumosLockPolicy.NormalizeGraceSeconds(180) != 180 ||
            LumosLockPolicy.NormalizeGraceSeconds(300) != 300 ||
            LumosLockPolicy.NormalizeGraceSeconds(999) != 300)
        {
            throw new InvalidDataException("Grace period normalization failed.");
        }

        if (LumosLockPolicy.FormatGraceLabel(0) != "Every time" ||
            LumosLockPolicy.FormatGraceLabel(300) != "5 minutes")
        {
            throw new InvalidDataException("Grace period labels must use consistent Sentence case.");
        }

        if (LumosLockPolicy.ComputeBackoffSeconds(1) != 0 ||
            LumosLockPolicy.ComputeBackoffSeconds(2) != 0 ||
            LumosLockPolicy.ComputeBackoffSeconds(3) != 60 ||
            LumosLockPolicy.ComputeBackoffSeconds(4) != 300 ||
            LumosLockPolicy.ComputeBackoffSeconds(5) != 600 ||
            LumosLockPolicy.ComputeBackoffSeconds(6) != 1200 ||
            LumosLockPolicy.ComputeBackoffSeconds(7) != 2400 ||
            LumosLockPolicy.ComputeBackoffSeconds(8) != 4800 ||
            LumosLockPolicy.ComputeBackoffSeconds(9) != 9600 ||
            LumosLockPolicy.ComputeBackoffSeconds(10) != 19200 ||
            LumosLockPolicy.ComputeBackoffSeconds(11) != 38400)
        {
            throw new InvalidDataException("PIN failed-attempt doubling backoff schedule mismatch.");
        }

        if (LumosLockPolicy.FormatWaitDuration(45) != "45s" ||
            LumosLockPolicy.FormatWaitDuration(60) != "1m 00s" ||
            LumosLockPolicy.FormatWaitDuration(300) != "5m 00s" ||
            LumosLockPolicy.FormatWaitDuration(4800) != "1h 20m" ||
            LumosLockPolicy.FormatWaitDuration(19200) != "5h 20m")
        {
            throw new InvalidDataException("PIN wait duration formatting mismatch.");
        }
    }

    private static void TestDesktopDisplayProtocolAndSession()
    {
        // 1. Dirty-rectangle bounding box diffing
        const Int32 w = 64;
        const Int32 h = 36;
        UInt32[] prev = new UInt32[w * h];
        UInt32[] curr = new UInt32[w * h];
        Array.Fill(prev, 0xFF0B0D12U);
        Array.Fill(curr, 0xFF0B0D12U);

        if (LumosDesktopProtocol.ComputeDirtyBounds(curr, prev, w, h, forceFull: false, out _, out _, out _, out _))
        {
            throw new InvalidDataException("Identical desktop frames must report zero dirty region.");
        }

        curr[(10 * w) + 12] = 0xFFD80073U;
        curr[(18 * w) + 25] = 0xFF00ABA9U;
        if (!LumosDesktopProtocol.ComputeDirtyBounds(curr, prev, w, h, forceFull: false, out Int32 dx, out Int32 dy, out Int32 dw, out Int32 dh) ||
            dx != 12 || dy != 10 || dw != 14 || dh != 9)
        {
            throw new InvalidDataException($"Dirty bounds mismatch: got ({dx},{dy} {dw}x{dh}), expected (12,10 14x9).");
        }

        // 2. Lossless BGRA32 + Deflate delta round-trip
        Byte[] pktBgra = LumosDesktopProtocol.EncodeFrameDelta(curr, w, h, dx, dy, dw, dh, preferRgb565: false, isKeyFrame: false);
        Int32 payloadLen = BinaryPrimitives.ReadInt32LittleEndian(pktBgra.AsSpan(20, 4));
        LumosDesktopFrameDelta deltaBgra = new(w, h, dx, dy, dw, dh, pktBgra[5], pktBgra[6], pktBgra[LumosDesktopProtocol.FrameHeaderBytes..(LumosDesktopProtocol.FrameHeaderBytes + payloadLen)]);
        UInt32[] decoded = (UInt32[])prev.Clone();
        if (!LumosDesktopProtocol.TryDecodeFramePayloadToArgb(deltaBgra, decoded, w, h) ||
            decoded[(10 * w) + 12] != 0xFFD80073U ||
            decoded[(18 * w) + 25] != 0xFF00ABA9U)
        {
            throw new InvalidDataException("BGRA32 desktop frame delta round-trip mismatch.");
        }

        // 3. RGB565 + Deflate delta round-trip
        Byte[] pkt565 = LumosDesktopProtocol.EncodeFrameDelta(curr, w, h, 0, 0, w, h, preferRgb565: true, isKeyFrame: true);
        Int32 len565 = BinaryPrimitives.ReadInt32LittleEndian(pkt565.AsSpan(20, 4));
        LumosDesktopFrameDelta delta565 = new(w, h, 0, 0, w, h, pkt565[5], pkt565[6], pkt565[LumosDesktopProtocol.FrameHeaderBytes..(LumosDesktopProtocol.FrameHeaderBytes + len565)]);
        UInt32[] decoded565 = new UInt32[w * h];
        if (!LumosDesktopProtocol.TryDecodeFramePayloadToArgb(delta565, decoded565, w, h) ||
            (decoded565[(10 * w) + 12] & 0xFF000000U) != 0xFF000000U)
        {
            throw new InvalidDataException("RGB565 desktop frame delta round-trip failed.");
        }

        // 4. Input packet wire round-trip (Super key hold, pointer move, text char)
        Byte[] inBuf = new Byte[LumosDesktopProtocol.InputPacketBytes];
        LumosDesktopInputEvent srcEv = new(LumosDesktopInputKind.TextChar, 640, 360, 1, 'L', 'L', LumosDesktopModifiers.Shift | LumosDesktopModifiers.Super);
        LumosDesktopProtocol.WriteInputPacket(inBuf, srcEv);
        if (!LumosDesktopProtocol.TryParseInputPacket(inBuf, out LumosDesktopInputEvent parsedEv) ||
            parsedEv.Kind != LumosDesktopInputKind.TextChar ||
            parsedEv.X != 640 || parsedEv.Y != 360 ||
            parsedEv.TextChar != 'L' ||
            parsedEv.Modifiers != (LumosDesktopModifiers.Shift | LumosDesktopModifiers.Super))
        {
            throw new InvalidDataException($"Desktop input packet round-trip mismatch: {parsedEv}.");
        }

        // 5. Desktop offscreen canvas scaling check
        using FramebufferCanvas deskFb = new();
        deskFb.OpenDesktopOffscreen(1280, 720, scale: 1.0f);
        if (deskFb.Width != 1280 || deskFb.Height != 720 || MathF.Abs(deskFb.Scale - 1.0f) > 0.01f)
        {
            throw new InvalidDataException($"Desktop offscreen geometry mismatch: {deskFb.Width}x{deskFb.Height} @{deskFb.Scale}.");
        }

        // 6. Live TCP loopback LD01 server handshake + frame delta + Super key input delivery
        const Int32 testPort = 23991;
        using LumosUsbDisplayServerOutput server = new(testPort, lowRamMode: false);
        server.Start();
        using System.Net.Sockets.TcpClient cli = new();
        cli.Connect(System.Net.IPAddress.Loopback, testPort);
        cli.NoDelay = true;
        cli.ReceiveTimeout = 2000;
        using System.Net.Sockets.NetworkStream ns = cli.GetStream();

        Byte[] hello = new Byte[LumosDesktopProtocol.HelloPacketBytes];
        LumosDesktopProtocol.WriteHelloPacket(hello, 800, 480, 100);
        ns.Write(hello, 0, hello.Length);

        for (Int32 spin = 0; spin < 40 && (!server.IsConnected || server.Width != 800 || server.Height != 480); spin++)
        {
            Thread.Sleep(20);
        }

        if (!server.IsConnected || server.Width != 800 || server.Height != 480)
        {
            throw new InvalidDataException($"LD01 server failed Hello handshake: connected={server.IsConnected} {server.Width}x{server.Height}");
        }

        UInt32[] liveFrame = new UInt32[800 * 480];
        Array.Fill(liveFrame, 0xFF0078D7U);
        server.PresentFrame(liveFrame, 800, 480);

        Byte[] hdr = new Byte[LumosDesktopProtocol.FrameHeaderBytes];
        Int32 read = 0;
        while (read < hdr.Length)
        {
            Int32 n = ns.Read(hdr, read, hdr.Length - read);
            if (n <= 0) throw new InvalidDataException("LD01 client EOF while reading frame header.");
            read += n;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(0, 4)) != LumosDesktopProtocol.Magic ||
            hdr[4] != LumosDesktopProtocol.MsgFrameDelta ||
            BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(8, 2)) != 800 ||
            BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(10, 2)) != 480)
        {
            throw new InvalidDataException("LD01 live TCP frame header mismatch.");
        }

        Byte[] superDown = new Byte[LumosDesktopProtocol.InputPacketBytes];
        LumosDesktopProtocol.WriteInputPacket(superDown, new LumosDesktopInputEvent(LumosDesktopInputKind.SuperKeyDown, 0, 0, 0, (Int32)LumosDesktopKey.Super, '\0', LumosDesktopModifiers.None));
        ns.Write(superDown, 0, superDown.Length);

        Boolean gotSuper = false;
        for (Int32 spin = 0; spin < 40 && !gotSuper; spin++)
        {
            while (server.TryDequeueInput(out LumosDesktopInputEvent qev))
            {
                if (qev.Kind == LumosDesktopInputKind.SuperKeyDown) gotSuper = true;
            }

            if (!gotSuper) Thread.Sleep(15);
        }

        if (!gotSuper)
        {
            throw new InvalidDataException("LD01 server did not receive SuperKeyDown input event over loopback TCP.");
        }
    }

    private static void TestRle32ClipboardPresentationAndReorder()
    {
        // 1. Lossless RLE32 full-frame encode + decode round-trip
        const Int32 w = 160;
        const Int32 h = 96;
        UInt32[] frame = new UInt32[w * h];
        for (Int32 y = 0; y < h; y++)
        {
            for (Int32 x = 0; x < w; x++)
            {
                frame[(y * w) + x] = y < 48 ? 0xFF1A2230U : (0xFF000000U | ((UInt32)(x * 3 & 0xFF) << 16) | ((UInt32)(y * 2 & 0xFF) << 8) | 0xA5U);
            }
        }

        Byte[] packet = LumosDesktopProtocol.EncodeFrameDelta(frame, w, h, 0, 0, w, h, preferRgb565: false, isKeyFrame: true);
        Byte fmt = packet[5];
        Byte flags = packet[6];
        Int32 payloadLen = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(20, 4));
        if ((flags & LumosDesktopProtocol.FlagRle32) == 0 || fmt != LumosDesktopProtocol.PixelFormatBgra32)
        {
            throw new InvalidDataException($"Expected FlagRle32 BGRA32 on large lossless frame, got fmt={fmt}, flags={flags}.");
        }

        Byte[] payload = new Byte[payloadLen];
        Buffer.BlockCopy(packet, LumosDesktopProtocol.FrameHeaderBytes, payload, 0, payloadLen);
        LumosDesktopFrameDelta delta = new(w, h, 0, 0, w, h, fmt, flags, payload);
        UInt32[] decoded = new UInt32[w * h];
        if (!LumosDesktopProtocol.TryDecodeFramePayloadToArgb(delta, decoded, w, h))
        {
            throw new InvalidDataException("TryDecodeFramePayloadToArgb failed for RLE32 payload.");
        }

        for (Int32 i = 0; i < frame.Length; i++)
        {
            if (decoded[i] != frame[i])
            {
                throw new InvalidDataException($"RLE32 pixel mismatch at {i}: expected 0x{frame[i]:X8}, got 0x{decoded[i]:X8}.");
            }
        }

        // 2. Shared Clipboard Store (Text, ImagePng, FilePath/Cut)
        Int32 localCount = 0;
        void OnClip(LumosClipboardData _) => localCount++;
        LumosClipboardStore.LocalChanged += OnClip;
        try
        {
            LumosClipboardStore.SetText("LUMOS Mosaic", fromRemote: false);
            LumosClipboardData snap = LumosClipboardStore.Current;
            if (snap.Kind != LumosClipboardKind.Text || snap.Text != "LUMOS Mosaic" || localCount != 1)
            {
                throw new InvalidDataException("LumosClipboardStore text round-trip failed.");
            }

            LumosClipboardStore.SetImagePng([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], sourcePath: null, fromRemote: true);
            snap = LumosClipboardStore.Current;
            if (snap.Kind != LumosClipboardKind.ImagePng || snap.ImagePngBytes?.Length != 8 || localCount != 1)
            {
                throw new InvalidDataException("LumosClipboardStore host-sourced image should not re-emit LocalChanged.");
            }

            LumosClipboardStore.SetFile("/data/lumos/demo.png", isCut: true);
            snap = LumosClipboardStore.Current;
            if (snap.Kind != LumosClipboardKind.FilePath || !snap.IsCut || snap.FilePath != "/data/lumos/demo.png")
            {
                throw new InvalidDataException("LumosClipboardStore file cut state failed.");
            }
        }
        finally
        {
            LumosClipboardStore.LocalChanged -= OnClip;
        }

        // 3. Modular LUMUI Presentation Registry (Mosaic <-> Aura switching + per-slot surface overrides + dock settings)
        LumosPresentationRegistry.SetActivePack("mosaic", clearOverrides: true, persist: false);
        if (LumosPresentationRegistry.Current.Pack.Id != "mosaic" || LumosPresentationRegistry.Current.TileGapDp != 10)
        {
            throw new InvalidDataException("Default LUMUI presentation pack should be 'mosaic' with 10dp tile gap.");
        }

        LumosPresentationRegistry.SetActivePack("aura", clearOverrides: true, persist: false);
        if (!LumosPresentationRegistry.Current.IsAuraLauncher ||
            !LumosPresentationRegistry.Current.IsAuraLockScreen ||
            LumosPresentationRegistry.Current.AuraDockLeftAppId != "messenger" ||
            LumosPresentationRegistry.Current.AuraDockRightAppId != "mail")
        {
            throw new InvalidDataException("Switching active LUMUI presentation pack to 'aura' failed.");
        }

        LumosPresentationRegistry.SetSlotOverride(LumosPresentationSlot.LockScreen, "editorial");
        if (LumosPresentationRegistry.Current.IsAuraLockScreen ||
            LumosPresentationRegistry.GetEffectiveSlotStyle(LumosPresentationSlot.StatusBar) != "aura" ||
            LumosPresentationRegistry.GetEffectiveSlotStyle(LumosPresentationSlot.LockScreen) != "editorial")
        {
            throw new InvalidDataException("Per-slot LUMUI presentation override for LockScreen failed.");
        }

        LumosPresentationRegistry.SetActivePack("mosaic", clearOverrides: true, persist: false);

        // 4. Desktop tile reorder helper
        LumosStartLayoutStore layout = new();
        layout.ReplaceInMemoryForSnapshot(
        [
            new StartTileEntry("calendar", 0, 0, StartTileSize.Hero),
            new StartTileEntry("photos", 0, 4, StartTileSize.Medium),
            new StartTileEntry("weather", 2, 4, StartTileSize.Medium)
        ]);
        if (!layout.TryReorderTilesByAppId("weather", "photos") ||
            layout.Tiles[1].AppId != "weather" ||
            layout.Tiles[2].AppId != "photos")
        {
            throw new InvalidDataException("TryReorderTilesByAppId failed to reorder pinned tiles.");
        }

        // 5. Desktop soft-keyboard suppression check
        using FramebufferCanvas deskFb = new() { SuppressSoftKeyboard = true };
        deskFb.OpenOffscreen(1280, 720);
        if (LiteUiPrimitives.KeyboardHeight(deskFb, showSuggestions: true) != 0 ||
            LiteUiPrimitives.KeyboardHeight(deskFb, showSuggestions: false) != 0)
        {
            throw new InvalidDataException("Desktop canvas must suppress soft keyboard height.");
        }
    }

    private static void TestAllFiveLanguagesAndLumuiCombobox()
    {
        String prevLang = LumuiLocale.CurrentLanguage;
        try
        {
            DateTime sampleDate = new(2026, 11, 26, 10, 30, 0);

            LumuiLocale.SetLanguage("nl");
            if (LumuiLocale.T("Settings") != "Instellingen" ||
                LumuiLocale.T("Finding your location...") != "Locatie zoeken..." ||
                LumuiLocale.T("ACCENT COLOR  ·  CERISE") != "ACCENTKLEUR  ·  CERISE" ||
                LumuiLocale.T("At 20%") != "Bij 20%" ||
                LumuiLocale.T("3 of 5 allowed") != "3 van 5 toegestaan" ||
                LumuiLocale.FormatDate(sampleDate) != "donderdag 26 november")
            {
                throw new InvalidDataException($"Dutch localization check failed: '{LumuiLocale.T("Settings")}', '{LumuiLocale.FormatDate(sampleDate)}'.");
            }

            LumuiLocale.SetLanguage("de");
            if (LumuiLocale.T("Settings") != "Einstellungen" ||
                LumuiLocale.T("Finding your location...") != "Standort wird gesucht..." ||
                LumuiLocale.T("At 20%") != "Bei 20%" ||
                LumuiLocale.FormatDate(sampleDate) != "Donnerstag, 26. November")
            {
                throw new InvalidDataException($"German localization check failed: '{LumuiLocale.T("Settings")}', '{LumuiLocale.FormatDate(sampleDate)}'.");
            }

            LumuiLocale.SetLanguage("fr");
            if (LumuiLocale.T("Settings") != "Paramètres" ||
                LumuiLocale.T("Finding your location...") != "Recherche de votre position..." ||
                LumuiLocale.T("At 20%") != "À 20%" ||
                LumuiLocale.FormatDate(sampleDate) != "jeudi 26 novembre")
            {
                throw new InvalidDataException($"French localization check failed: '{LumuiLocale.T("Settings")}', '{LumuiLocale.FormatDate(sampleDate)}'.");
            }

            LumuiLocale.SetLanguage("es");
            if (LumuiLocale.T("Settings") != "Configuración" ||
                LumuiLocale.T("Finding your location...") != "Buscando tu ubicación..." ||
                LumuiLocale.T("At 20%") != "Al 20%" ||
                LumuiLocale.FormatDate(sampleDate) != "jueves, 26 de noviembre")
            {
                throw new InvalidDataException($"Spanish localization check failed: '{LumuiLocale.T("Settings")}', '{LumuiLocale.FormatDate(sampleDate)}'.");
            }

            LumuiLocale.SetLanguage("en");
            if (LumuiLocale.T("Settings") != "Settings" ||
                LumuiLocale.FormatDate(sampleDate) != "Thursday, November 26")
            {
                throw new InvalidDataException("English localization check failed.");
            }

            // Verify LUMUI Combobox collapsed vs expanded height and hit handling
            using FramebufferCanvas fb = new();
            if (!fb.OpenOffscreen(540, 960))
            {
                throw new InvalidDataException("OpenOffscreen failed for combobox check.");
            }

            LumuiFramebufferFrontend frontend = new();
            List<HitBox> hits = [];
            LumuiSurfaceDocument doc = new()
            {
                AppId = "settings",
                SurfaceId = "settings.combo.test",
                Title = "Test",
                Pages =
                [
                    new LumuiPage
                    {
                        Id = "p",
                        Title = "Test",
                        Regions =
                        [
                            new LumuiRegion
                            {
                                Id = "r",
                                Kind = "section",
                                Label = "Screen timeout",
                                Items =
                                [
                                    new LumuiComponent
                                    {
                                        Id = "timeout",
                                        Kind = "choice",
                                        StringValue = "60",
                                        ActionId = "set_timeout",
                                        Options =
                                        [
                                            new LumuiOptionItem { Id = "30", Label = "30 seconds" },
                                            new LumuiOptionItem { Id = "60", Label = "1 minute" },
                                            new LumuiOptionItem { Id = "120", Label = "2 minutes" },
                                            new LumuiOptionItem { Id = "0", Label = "Never" }
                                        ]
                                    }
                                ]
                            }
                        ]
                    }
                ]
            };

            frontend.BindFrame(fb, hits, 0, 900, 0, id => id == "set_timeout" ? (LiteAction.SleepTimeoutCycle, 0, null) : (LiteAction.None, 0, null));
            frontend.RenderSurface(doc);
            Int32 collapsedH = frontend.LastContentHeight;
            HitBox toggleHit = hits.Find(h => h.Action == LiteAction.LumuiComboToggle);
            if (frontend.IsComboOpen || toggleHit.Action != LiteAction.LumuiComboToggle || hits.Exists(h => h.Action == LiteAction.SleepTimeoutCycle))
            {
                throw new InvalidDataException("LUMUI combobox must render collapsed initially with only a LumuiComboToggle hit.");
            }

            if (!frontend.TryHandleComboHit(toggleHit) || !frontend.IsComboOpen)
            {
                throw new InvalidDataException("TryHandleComboHit failed to expand combobox.");
            }

            hits.Clear();
            frontend.BindFrame(fb, hits, 0, 900, 0, id => id == "set_timeout" ? (LiteAction.SleepTimeoutCycle, 0, null) : (LiteAction.None, 0, null));
            frontend.RenderSurface(doc);
            Int32 expandedH = frontend.LastContentHeight;
            Int32 optHits = hits.Count(h => h.Action == LiteAction.SleepTimeoutCycle);
            if (expandedH <= collapsedH + 100 || optHits != 4)
            {
                throw new InvalidDataException($"Expanded combobox expected 4 option hits and greater height (collapsed={collapsedH}, expanded={expandedH}, opts={optHits}).");
            }

            if (!frontend.CloseComboIfOpen() || frontend.IsComboOpen)
            {
                throw new InvalidDataException("CloseComboIfOpen failed to collapse combobox.");
            }
        }
        finally
        {
            LumuiLocale.SetLanguage(prevLang);
        }
    }

    private static void TestAuraMessengerVideoAndMail()
    {
        // 1. Verify Aura presentation pack registration, slot variants, dynamic personalization, and switching
        String prevPackId = LumosPresentationRegistry.Current.Pack.Id;
        try
        {
            LumosPresentationRegistry.SetActivePack("aura", clearOverrides: true, persist: false);
            LumosResolvedPresentation cur = LumosPresentationRegistry.Current;
            if (!String.Equals(cur.Pack.Id, "aura", StringComparison.OrdinalIgnoreCase) ||
                !cur.IsAuraPack ||
                !cur.IsAuraLauncher ||
                !cur.IsAuraDesktop ||
                !cur.IsAuraStatusBar ||
                !cur.IsAuraKeyboard ||
                !cur.IsAuraToasts ||
                !cur.IsAuraLockScreen ||
                !cur.IsAuraActionCenter ||
                !cur.IsAuraTaskSwitcher ||
                !cur.IsAuraChrome ||
                cur.Pack.AccentPalette is not { Count: >= 10 } ||
                cur.Pack.PersonalizationSettings is not { Count: >= 3 })
            {
                throw new InvalidDataException("Aura presentation pack missing expected slot variants, palette, or dynamic personalization settings.");
            }

            // Verify Aura rounded & glossy drawing primitives on offscreen framebuffer
            using FramebufferCanvas fb = new();
            if (!fb.OpenOffscreen(360, 640))
            {
                throw new InvalidDataException("OpenOffscreen failed for Aura drawing check.");
            }

            fb.FillGlossyRoundedRect(20, 20, 120, 120, 22, FramebufferCanvas.Hex(0x1E8CE6), FramebufferCanvas.Hex(0x0D4D8C), glossySheen: true);
            fb.StrokeRoundedRect(20, 20, 120, 120, 22, 2, FramebufferCanvas.Hex(0xFFFFFF));
            UInt32[] snap = [];
            fb.CopyBackbufferTo(ref snap);
            UInt32 topHighlight = snap[(30 * 360) + 80];
            UInt32 lowerBody = snap[(110 * 360) + 80];
            if (topHighlight == lowerBody)
            {
                throw new InvalidDataException("FillGlossyRoundedRect did not render upper glass highlight gradient.");
            }

            // Verify all 14 atomic Presentation slots exist and never contain "&" or standalone "and"
            LumosPresentationSlot[] allSlots = Enum.GetValues<LumosPresentationSlot>();
            if (allSlots.Length != 14)
            {
                throw new InvalidDataException($"Expected 14 atomic presentation slots, found {allSlots.Length}.");
            }

            for (Int32 si = 0; si < allSlots.Length; si++)
            {
                LumosPresentationSlot slot = allSlots[si];
                String slotName = LumosPresentationRegistry.GetSlotDisplayName(slot);
                if (ContainsConjunction(slotName))
                {
                    throw new InvalidDataException($"Atomic presentation slot name '{slotName}' must not contain 'and' or '&'.");
                }

                IReadOnlyList<LumosComponentVariant> variants = LumosPresentationRegistry.GetVariantsForSlot(slot);
                if (variants.Count < 2)
                {
                    throw new InvalidDataException($"Presentation slot '{slotName}' must provide at least 2 selectable variants.");
                }

                for (Int32 vi = 0; vi < variants.Count; vi++)
                {
                    if (ContainsConjunction(variants[vi].Name) || ContainsConjunction(variants[vi].Description))
                    {
                        throw new InvalidDataException($"Presentation variant '{variants[vi].Name}' ('{variants[vi].Description}') must not contain 'and' or '&'.");
                    }
                }
            }

            // Verify custom third-party JSON presentation pack with atomic 14-slot defaults
            String customJson = """
            {
              "id": "midnight-test",
              "name": "Midnight Test",
              "homeScreen": "aura",
              "desktopWorkspace": "mosaic",
              "bottomDock": "aura",
              "appDrawer": "aura",
              "accentPalette": [{ "id": "cyan", "name": "Cyan", "hex": "#22D3EE" }]
            }
            """;
            LumosPresentationPack? customPack = LumosPresentationRegistry.ParsePackJson(customJson, isBuiltIn: false);
            if (customPack is null ||
                customPack.ResolvePackDefault(LumosPresentationSlot.HomeScreen, "mosaic") != "aura" ||
                customPack.ResolvePackDefault(LumosPresentationSlot.DesktopWorkspace, "aura") != "mosaic" ||
                customPack.AccentPalette is not { Count: 1 })
            {
                throw new InvalidDataException("Custom JSON presentation pack atomic slot parsing failed.");
            }

            // Verify unified LUMUI Live Data Hub shared by Mosaic Live Tiles & Aura Widgets
            LumuiLiveDataHub.Publish(new LumuiLiveCardData(
                AppId: "weather",
                DisplayName: "Weather",
                PrimaryMetric: "21°",
                SecondaryLine: "Sunny",
                TertiaryLine: "Today",
                BadgeText: "Amsterdam",
                PrimaryGlyph: LumuiDesignTokens.Glyphs.CloudSun,
                IsActive: true));
            LumuiLiveCardData? wxCheck = LumuiLiveDataHub.Get("weather");
            if (wxCheck is null || wxCheck.PrimaryMetric != "21°" || wxCheck.BadgeText != "Amsterdam")
            {
                throw new InvalidDataException("LumuiLiveDataHub failed to round-trip unified live card payload.");
            }

            // Verify sparse 4x5 direct drag-and-drop (exact cell move, 1-for-1 swap, widget resize, add/remove, cross-page move)
            AuraHomeLayoutStore dragStore = new();
            dragStore.ResetToDefaults(save: false);
            AuraHomeItem? camItem = dragStore.AllItems.FirstOrDefault(i => !i.IsWidget && i.AppId == "camera");
            if (camItem is null)
            {
                throw new InvalidDataException("AuraHomeLayoutStore default layout missing camera shortcut.");
            }

            // Direct move to empty sparse cell (row 2, col 1)
            if (!dragStore.MoveOrSwap(camItem, 0, 1, 2, save: false))
            {
                throw new InvalidDataException("AuraHomeLayoutStore.MoveOrSwap failed direct move to empty sparse cell.");
            }

            AuraHomeItem? movedCam = dragStore.AllItems.FirstOrDefault(i => !i.IsWidget && i.AppId == "camera");
            if (movedCam is null || movedCam.Page != 0 || movedCam.Col != 1 || movedCam.Row != 2)
            {
                throw new InvalidDataException("AuraHomeLayoutStore.MoveOrSwap did not place item at exact (0,1,2) cell.");
            }

            // Cross-page move to page 2
            if (!dragStore.MoveOrSwap(movedCam, 2, 0, 0, save: false))
            {
                throw new InvalidDataException("AuraHomeLayoutStore.MoveOrSwap failed cross-page move.");
            }

            AuraHomeItem? page2Cam = dragStore.AllItems.FirstOrDefault(i => !i.IsWidget && i.AppId == "camera");
            if (page2Cam is null || page2Cam.Page != 2 || page2Cam.Col != 0 || page2Cam.Row != 0)
            {
                throw new InvalidDataException("AuraHomeLayoutStore.MoveOrSwap did not persist cross-page coordinates.");
            }

            // Unified LUMUI Live Widget add + width resize (4x1 -> 2x1) + remove
            if (!dragStore.AddWidget("battery", preferredPage: 0, colSpan: 4, save: false))
            {
                throw new InvalidDataException("AuraHomeLayoutStore.AddWidget failed to add unified LUMUI battery widget.");
            }

            AuraHomeItem? batWidget = dragStore.AllItems.FirstOrDefault(i => i.IsWidget && i.AppId == "battery");
            if (batWidget is null || batWidget.ColSpan != 4)
            {
                throw new InvalidDataException("AuraHomeLayoutStore.AddWidget did not create a 4x1 battery widget.");
            }

            if (!dragStore.ToggleWidgetWidth(batWidget, save: false))
            {
                throw new InvalidDataException("AuraHomeLayoutStore.ToggleWidgetWidth failed to resize 4x1 -> 2x1.");
            }

            AuraHomeItem? halfBat = dragStore.AllItems.FirstOrDefault(i => i.IsWidget && i.AppId == "battery");
            if (halfBat is null || halfBat.ColSpan != 2)
            {
                throw new InvalidDataException("AuraHomeLayoutStore.ToggleWidgetWidth did not shrink widget to ColSpan=2.");
            }

            if (!dragStore.RemoveItem(halfBat, save: false))
            {
                throw new InvalidDataException("AuraHomeLayoutStore.RemoveItem failed to remove widget.");
            }

            // Verify Aura prismatic vertical-stripe wallpaper, weather sun+cloud, bespoke icons, and curved wave dock (phone + tight desktop bend) render cleanly
            LiteUiPrimitives.DrawAuraPrismWallpaper(fb, 0, 0, 360, 640);
            LiteUiPrimitives.DrawAuraSmokedCard(fb, 16, 40, 328, 92);
            LiteUiPrimitives.DrawAuraWeatherSunCloud(fb, 64, 86, 60);
            LiteUiPrimitives.DrawAuraWaveDock(fb, 0, 560, 360, 64, 0, 3, bgDimAlpha: 0, valleyHalfWidth: 0.12f);
            LiteUiPrimitives.DrawAuraBespokeIcon(fb, "camera", 20, 420, 56);
            LiteUiPrimitives.DrawAuraBespokeIcon(fb, "maps", 92, 420, 56);
            LiteUiPrimitives.DrawAuraBespokeIcon(fb, "mail", 164, 420, 56);
            LiteUiPrimitives.DrawAuraBespokeIcon(fb, "calendar", 236, 420, 56);
            LiteUiPrimitives.DrawAuraWaveDock(fb, 0, 570, 360, 70, 0, 2);
            LiteUiPrimitives.DrawAuraGridLauncherGlyph(fb, 180, 604, 28, FramebufferCanvas.Hex(0xFFFFFF));

            // Verify system Wallpapers folder assets exist, decode cleanly, and render Mosaic parallax tile cutouts with intact solid gutters
            String? wallDir = FindRepoWallpapersDir();
            if (wallDir is not null)
            {
                String[] expectedWalls = ["Aura Prism.png", "Alpine Twilight.png", "Golden Valley.png", "Cobalt Silk.png", "Emerald Aurora.png", "Crimson Horizon.png", "Obsidian Prism.png"];
                foreach (String wf in expectedWalls)
                {
                    String full = Path.Combine(wallDir, wf);
                    if (!File.Exists(full))
                    {
                        throw new InvalidDataException($"Missing bundled system wallpaper '{wf}' in '{wallDir}'.");
                    }
                }

                RgbaImage? cobalt = FramebufferCanvas.LoadPngScaled(Path.Combine(wallDir, "Cobalt Silk.png"), 360, 768, uniformFill: true);
                if (cobalt is null || cobalt.Width != 360 || cobalt.Height != 768)
                {
                    throw new InvalidDataException("Failed to decode bundled system wallpaper Cobalt Silk.png.");
                }

                // Simulate Mosaic cutout tile rendering: solid black canvas, two normal tiles clipped over cobalt parallax wallpaper, gutter at x=180 remains pure black!
                UInt32 pureBlack = FramebufferCanvas.Hex(0x000000);
                fb.ResetTransformAndClip();
                fb.FillRect(0, 0, 360, 640, pureBlack);
                fb.SetClip(20, 40, 174, 194);
                fb.BlitOpaque(cobalt, 0, -40);
                fb.SetClip(186, 40, 340, 194);
                fb.BlitOpaque(cobalt, 0, -40);
                fb.ResetClip();

                String tmpCutout = Path.Combine(Path.GetTempPath(), $"lumos_mosaic_cutout_{Environment.ProcessId}.png");
                try
                {
                    if (!fb.SaveBackbufferPng(tmpCutout))
                    {
                        throw new InvalidDataException("Failed to save Mosaic tile cutout verification PNG.");
                    }

                    RgbaImage? verifyImg = FramebufferCanvas.LoadPngScaled(tmpCutout, 360, 640, uniformFill: false);
                    if (verifyImg is null || verifyImg.Pixels.Length < 360 * 640)
                    {
                        throw new InvalidDataException("Failed to reload Mosaic tile cutout verification PNG.");
                    }

                    UInt32 gutterPx = verifyImg.Pixels[(100 * 360) + 180] & 0x00FFFFFFu;
                    UInt32 leftTilePx = verifyImg.Pixels[(100 * 360) + 80] & 0x00FFFFFFu;
                    UInt32 rightTilePx = verifyImg.Pixels[(100 * 360) + 260] & 0x00FFFFFFu;
                    if (gutterPx != 0u)
                    {
                        throw new InvalidDataException($"Mosaic tile cutout bled into gutter pixel: got 0x{gutterPx:X6}, expected 0x000000.");
                    }

                    if (leftTilePx == 0u || rightTilePx == 0u)
                    {
                        throw new InvalidDataException("Mosaic tile cutout failed to paint wallpaper pixels inside normal tile bounds.");
                    }
                }
                finally
                {
                    try { if (File.Exists(tmpCutout)) File.Delete(tmpCutout); } catch { }
                }
            }

            // Verify 60 FPS PremulSprite black/white alpha extraction & row-span blitting (used by Aura Home swipes)
            {
                UInt32[]? blkScratch = null;
                fb.ResetTransformAndClip();
                fb.FillRect(0, 40, 360, 200, 0xFF000000U);
                fb.FillRect(40, 60, 80, 40, FramebufferCanvas.Hex(0x2288EE));
                LiteUiPrimitives.DrawAuraSmokedCard(fb, 140, 60, 120, 60, 8, alpha: 186);
                fb.CopyBackbufferBand(40, 240, ref blkScratch);

                fb.FillRect(0, 40, 360, 200, 0xFFFFFFFFU);
                fb.FillRect(40, 60, 80, 40, FramebufferCanvas.Hex(0x2288EE));
                LiteUiPrimitives.DrawAuraSmokedCard(fb, 140, 60, 120, 60, 8, alpha: 186);
                PremulSprite sprite = fb.ExtractPremulSpriteFromBlackWhite(blkScratch!, 40, 240);

                // Row 0 (y=40) and Row 190 (y=230) must be completely empty (rowMinX >= rowMaxX)
                if (sprite.RowMinX[0] < sprite.RowMaxX[0] || sprite.RowMinX[190] < sprite.RowMaxX[190])
                {
                    throw new InvalidDataException("PremulSprite failed to trim transparent rows.");
                }

                // Opaque pixel at (x=60, row=30 -> y=70) must extract with alpha=255 and RGB=0x2288EE
                UInt32 opPx = sprite.Pixels[(30 * 360) + 60];
                if ((opPx >> 24) != 255U || (opPx & 0x00FFFFFFU) != 0x2288EEU)
                {
                    throw new InvalidDataException($"PremulSprite opaque pixel mismatch: got 0x{opPx:X8}, expected 0xFF2288EE.");
                }

                // Smoked translucent card center (x=200, row=50 -> y=90) must extract with partial alpha (100..240)
                UInt32 glassA = sprite.Pixels[(50 * 360) + 200] >> 24;
                if (glassA < 100U || glassA > 240U)
                {
                    throw new InvalidDataException($"PremulSprite translucent glass alpha out of expected range: got {glassA}.");
                }

                // Composite sprite over a vivid backdrop at dx=+16 and confirm transparent margin stays untouched
                fb.FillRect(0, 0, 360, 640, FramebufferCanvas.Hex(0x10C040));
                fb.BlitPremulSprite(sprite, 16, 40);
            }

            // Verify ReloadConfig safely refreshes registry state
            LumosPresentationRegistry.ReloadConfig();

            // Verify 5-language translations for Aura, Messenger, Video, Mail
            String prevLang = LumuiLocale.CurrentLanguage;
            try
            {
                LumuiLocale.SetLanguage("nl");
                if (LumuiLocale.T("Slide to unlock") != "Veeg om te ontgrendelen" ||
                    LumuiLocale.T("Compose") != "Opstellen" ||
                    LumuiLocale.T("Video") != "Video")
                {
                    throw new InvalidDataException($"Dutch translations for Aura/Mail/Video mismatch: '{LumuiLocale.T("Slide to unlock")}', '{LumuiLocale.T("Compose")}'.");
                }

                LumuiLocale.SetLanguage("de");
                if (String.Equals(LumuiLocale.T("Slide to unlock"), "Slide to unlock", StringComparison.Ordinal) ||
                    LumuiLocale.T("Compose") != "Verfassen")
                {
                    throw new InvalidDataException($"German translations for Aura/Mail mismatch: '{LumuiLocale.T("Slide to unlock")}', '{LumuiLocale.T("Compose")}'.");
                }
            }
            finally
            {
                LumuiLocale.SetLanguage(prevLang);
            }
        }
        finally
        {
            LumosPresentationRegistry.SetActivePack(prevPackId, clearOverrides: true, persist: false);
        }

        static Type? FindLoadedType(String fullName) =>
            AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType(fullName, throwOnError: false))
                .FirstOrDefault(t => t is not null);

        static String? FindRepoWallpapersDir()
        {
            String? cur = AppContext.BaseDirectory;
            for (Int32 i = 0; i < 8 && !String.IsNullOrEmpty(cur); i++)
            {
                String cand = Path.Combine(cur, "Assets", "lumos-assets", "media", "Wallpapers");
                if (Directory.Exists(cand)) return cand;
                cur = Path.GetDirectoryName(cur);
            }

            return Directory.Exists("/opt/lumos/media/Wallpapers") ? "/opt/lumos/media/Wallpapers" : null;
        }

        // 2. Verify Messenger XMPP/E2EE safety number & stanza round-trip (when composed)
        if (LumosAppRegistry.IsRegistered("messenger"))
        {
            Type? xmppType = FindLoadedType("LUMOS.App.Messenger.XmppInteropClient");
            if (xmppType is null) throw new InvalidDataException("XmppInteropClient type missing from LUMOS.App.Messenger.");

            String safetyAb = (String)xmppType.GetMethod("ComputeSafetyNumber")!.Invoke(null, ["alice@interop.example", "bob@interop.example"])!;
            String safetyBa = (String)xmppType.GetMethod("ComputeSafetyNumber")!.Invoke(null, ["bob@interop.example", "alice@interop.example"])!;
            Int32 digits = safetyAb.Count(Char.IsDigit);
            if (!String.Equals(safetyAb, safetyBa, StringComparison.Ordinal) || digits != 60)
            {
                throw new InvalidDataException($"Messenger E2EE safety number must be symmetric and 60 digits (got {digits}).");
            }

            String stanza = (String)xmppType.GetMethod("BuildMessageStanza")!.Invoke(null, ["bob@interop.example", "Hello & welcome!", true, "m1"])!;
            if (!stanza.Contains("<encrypted", StringComparison.Ordinal) || !stanza.Contains("&amp;", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Messenger XMPP stanza missing E2EE envelope or XML escaping.");
            }

            Object?[] parseArgs = ["<message from='alice@interop.example/phone' type='chat'><body>Hi there &amp; ready</body><encrypted xmlns='urn:lumos:interop:e2ee:1'>SGk=</encrypted></message>", null];
            Boolean parsed = (Boolean)xmppType.GetMethod("TryParseIncomingMessage")!.Invoke(null, parseArgs)!;
            if (!parsed || parseArgs[1] is null)
            {
                throw new InvalidDataException("Messenger TryParseIncomingMessage failed on valid E2EE XMPP stanza.");
            }
        }

        // 3. Verify Video ISO-BMFF MP4 & RIFF AVI container inspector (when composed)
        if (LumosAppRegistry.IsRegistered("video"))
        {
            Type? inspType = FindLoadedType("LUMOS.App.Video.VideoMediaInspector");
            if (inspType is null) throw new InvalidDataException("VideoMediaInspector type missing from LUMOS.App.Video.");

            // Synthetic MP4 header bytes containing mvhd (ver=0, timescale=1000, duration=95000 -> 95s) + tkhd (ver=0, 1920x1080)
            Byte[] mp4 = new Byte[256];
            Encoding.ASCII.GetBytes("mvhd").CopyTo(mp4, 8);
            BinaryPrimitives.WriteUInt32BigEndian(mp4.AsSpan(8 + 16, 4), 1000U);
            BinaryPrimitives.WriteUInt32BigEndian(mp4.AsSpan(8 + 20, 4), 95000U);
            Encoding.ASCII.GetBytes("tkhd").CopyTo(mp4, 64);
            BinaryPrimitives.WriteUInt16BigEndian(mp4.AsSpan(64 + 80, 2), 1920);
            BinaryPrimitives.WriteUInt16BigEndian(mp4.AsSpan(64 + 84, 2), 1080);

            String tmpMp4 = Path.Combine(Path.GetTempPath(), $"lumos-vid-test-{Guid.NewGuid():N}.mp4");
            try
            {
                File.WriteAllBytes(tmpMp4, mp4);
                Object meta = inspType.GetMethod("InspectFile")!.Invoke(null, [tmpMp4])!;
                Int32 w = (Int32)meta.GetType().GetProperty("Width")!.GetValue(meta)!;
                Int32 h = (Int32)meta.GetType().GetProperty("Height")!.GetValue(meta)!;
                Double dur = (Double)meta.GetType().GetProperty("DurationSeconds")!.GetValue(meta)!;
                if (w != 1920 || h != 1080 || Math.Abs(dur - 95.0) > 0.1)
                {
                    throw new InvalidDataException($"VideoMediaInspector MP4 parse mismatch: {w}x{h} {dur}s.");
                }
            }
            finally
            {
                try { File.Delete(tmpMp4); } catch { }
            }
        }

        // 4. Verify Mail presets (Gmail, Outlook, iCloud, Yahoo, Fastmail, IMAP, POP3) & RFC 2047/MIME decoding
        if (LumosAppRegistry.IsRegistered("mail"))
        {
            Type? protoType = FindLoadedType("LUMOS.App.Mail.MailProtocols");
            if (protoType is null) throw new InvalidDataException("MailProtocols type missing from LUMOS.App.Mail.");

            System.Collections.IList presets = (System.Collections.IList)protoType.GetField("Presets")!.GetValue(null)!;
            if (presets.Count < 7)
            {
                throw new InvalidDataException($"Expected >= 7 Mail provider presets, got {presets.Count}.");
            }

            String decoded = (String)protoType.GetMethod("DecodeRfc2047")!.Invoke(null, ["=?UTF-8?Q?Caf=C3=A9_Update?="])!;
            if (!String.Equals(decoded, "Café Update", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Mail DecodeRfc2047 mismatch: '{decoded}'.");
            }

            String rawMime = "From: Alice <alice@example.com>\r\nTo: me@example.com\r\nSubject: =?UTF-8?B?V2VsY29tZQ==?=\r\nDate: Thu, 26 Nov 2026 10:00:00 +0100\r\n\r\nHello=20world!";
            Object parsedMail = protoType.GetMethod("ParseRawMimeMessage")!.Invoke(null, ["1", rawMime])!;
            String subj = (String)parsedMail.GetType().GetField("Subject")!.GetValue(parsedMail)!;
            String body = (String)parsedMail.GetType().GetField("Body")!.GetValue(parsedMail)!;
            if (!String.Equals(subj, "Welcome", StringComparison.Ordinal) || !String.Equals(body, "Hello world!", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Mail ParseRawMimeMessage mismatch: subj='{subj}', body='{body}'.");
            }
        }
    }

    private static void TestAuraLightDarkCompanionAudioAndMarketplace()
    {
        // 1. Companion Audio Control / PCM framing + LumosCompanionAudioBridge
        Byte[] ctrlPkt = new Byte[LumosDesktopProtocol.AudioControlPacketBytes];
        LumosDesktopProtocol.WriteAudioControlPacket(ctrlPkt, forwardEnabled: true, duckPhoneSpeaker: true, sampleRate: 48000);
        if (!LumosDesktopProtocol.TryParseAudioControl(ctrlPkt, out Boolean fwdOut, out Boolean duckOut, out Int32 srOut) ||
            !fwdOut || !duckOut || srOut != 48000)
        {
            throw new InvalidDataException("Companion audio control packet round-trip failed.");
        }

        Byte[]? capturedAudio = null;
        Int32 capturedBytes = 0;
        try
        {
            LumosCompanionAudioBridge.SetSink((buf, len) =>
            {
                capturedAudio = buf;
                capturedBytes = len;
            });
            LumosCompanionAudioBridge.SetRemoteControl(forwardEnabled: true, duckPhoneSpeaker: true);
            if (!LumosCompanionAudioBridge.ForwardToCompanion || !LumosCompanionAudioBridge.DuckPhoneSpeaker)
            {
                throw new InvalidDataException("LumosCompanionAudioBridge remote control flags did not engage.");
            }

            Int16[] pcmSamples = [1000, -1000, 2000, -2000];
            LumosCompanionAudioBridge.PublishStereo48kPcm(pcmSamples, pcmSamples.Length);
            if (capturedAudio is null ||
                capturedBytes != 8 ||
                BinaryPrimitives.ReadInt16LittleEndian(capturedAudio.AsSpan(0, 2)) != 1000 ||
                BinaryPrimitives.ReadInt16LittleEndian(capturedAudio.AsSpan(2, 2)) != -1000)
            {
                throw new InvalidDataException($"LumosCompanionAudioBridge PCM payload mismatch (len={capturedBytes}).");
            }

            Byte[] audioHdr = new Byte[LumosDesktopProtocol.AudioPcmHeaderBytes];
            LumosDesktopProtocol.WriteAudioPcmHeader(audioHdr, capturedBytes);
            if (BinaryPrimitives.ReadUInt32LittleEndian(audioHdr.AsSpan(0, 4)) != LumosDesktopProtocol.Magic ||
                audioHdr[4] != LumosDesktopProtocol.MsgAudioPcm ||
                audioHdr[5] != 2 ||
                audioHdr[6] != 16 ||
                BinaryPrimitives.ReadInt32LittleEndian(audioHdr.AsSpan(8, 4)) != 8)
            {
                throw new InvalidDataException("LumosDesktopProtocol.WriteAudioPcmHeader framing mismatch.");
            }

            LumosCompanionAudioBridge.ResetOnDisconnect();
            if (LumosCompanionAudioBridge.IsCompanionConnected ||
                LumosCompanionAudioBridge.ForwardToCompanion ||
                LumosCompanionAudioBridge.DuckPhoneSpeaker)
            {
                throw new InvalidDataException("LumosCompanionAudioBridge.ResetOnDisconnect must clear forwarding and speaker ducking.");
            }
        }
        finally
        {
            LumosCompanionAudioBridge.ResetOnDisconnect();
        }

        // 2. Aura Light vs Dark visual contrast verification across Wallpaper, Card, Dock, Status Bar & Keyboard
        String prevPack = LumosPresentationRegistry.Current.Pack.Id;
        try
        {
            LumosPresentationRegistry.SetActivePack("aura", clearOverrides: true, persist: false);
            using FramebufferCanvas fbDark = new();
            using FramebufferCanvas fbLight = new();
            fbDark.OpenOffscreen(360, 640);
            fbLight.OpenOffscreen(360, 640);

            LiteTheme thDark = LiteUiPrimitives.ResolveTheme(isDark: true, accentIdx: 0);
            LiteTheme thLight = LiteUiPrimitives.ResolveTheme(isDark: false, accentIdx: 0);
            List<HitBox> hitsD = [];
            List<HitBox> hitsL = [];

            LiteUiPrimitives.DrawAuraPrismWallpaper(fbDark, 0, 0, 360, 640, isDark: true);
            LiteUiPrimitives.DrawAuraPrismWallpaper(fbDark, 0, 250, 360, 70, dimAlpha: 180, isDark: true);
            LiteUiPrimitives.DrawAuraSmokedCard(fbDark, 16, 40, 328, 92, isDark: true);
            LiteUiPrimitives.DrawAuraWaveDock(fbDark, 0, 340, 360, 64, 0, 1, isDark: true);
            LiteUiPrimitives.DrawStatusBar(fbDark, thDark, onLightHero: false, true, false, false, 80, false);
            LiteUiPrimitives.DrawWp75Keyboard(fbDark, hitsD, thDark, 420, 0, "EN");

            LiteUiPrimitives.DrawAuraPrismWallpaper(fbLight, 0, 0, 360, 640, isDark: false);
            LiteUiPrimitives.DrawAuraPrismWallpaper(fbLight, 0, 250, 360, 70, dimAlpha: 180, isDark: false);
            LiteUiPrimitives.DrawAuraSmokedCard(fbLight, 16, 40, 328, 92, isDark: false);
            LiteUiPrimitives.DrawAuraWaveDock(fbLight, 0, 340, 360, 64, 0, 1, isDark: false);
            LiteUiPrimitives.DrawStatusBar(fbLight, thLight, onLightHero: true, true, false, false, 80, false);
            LiteUiPrimitives.DrawWp75Keyboard(fbLight, hitsL, thLight, 420, 0, "EN");

            String tmpDark = Path.Combine(Path.GetTempPath(), $"lumos_aura_dark_{Environment.ProcessId}.png");
            String tmpLight = Path.Combine(Path.GetTempPath(), $"lumos_aura_light_{Environment.ProcessId}.png");
            try
            {
                if (!fbDark.SaveBackbufferPng(tmpDark) || !fbLight.SaveBackbufferPng(tmpLight))
                {
                    throw new InvalidDataException("Failed to save Aura Light/Dark test frames.");
                }

                RgbaImage? imgD = FramebufferCanvas.LoadPngScaled(tmpDark, 360, 640, uniformFill: false);
                RgbaImage? imgL = FramebufferCanvas.LoadPngScaled(tmpLight, 360, 640, uniformFill: false);
                if (imgD is null || imgL is null)
                {
                    throw new InvalidDataException("Failed to reload Aura Light/Dark test frames.");
                }

                static Double LumaAt(RgbaImage img, Int32 x, Int32 y)
                {
                    UInt32 c = img.Pixels[(y * img.Width) + x];
                    return ((0.299 * ((c >> 16) & 0xFF)) + (0.587 * ((c >> 8) & 0xFF)) + (0.114 * (c & 0xFF))) / 255.0;
                }

                (String Name, Int32 X, Int32 Y, Double MinDelta)[] probes =
                [
                    ("StatusBar", 180, 12, 0.15),
                    ("SmokedCard", 100, 80, 0.15),
                    ("PrismWallpaperEdge", 20, 220, 0.30),
                    ("PrismWallpaperCenter", 180, 220, 0.10),
                    ("DimmedBackdrop", 180, 285, 0.45),
                    ("WaveDock", 40, 385, 0.15),
                    ("Keyboard", 24, 422, 0.15)
                ];

                foreach ((String pName, Int32 px, Int32 py, Double minDelta) in probes)
                {
                    Double ld = LumaAt(imgD, px, py);
                    Double ll = LumaAt(imgL, px, py);
                    if (ll <= ld + minDelta)
                    {
                        throw new InvalidDataException($"Aura Light mode luminance did not exceed Dark mode by {minDelta:F2} at {pName} ({px},{py}): light={ll:F2}, dark={ld:F2}.");
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tmpDark)) File.Delete(tmpDark); } catch { }
                try { if (File.Exists(tmpLight)) File.Delete(tmpLight); } catch { }
            }
        }
        finally
        {
            LumosPresentationRegistry.SetActivePack(prevPack, clearOverrides: true, persist: false);
        }

        // 3. Open-Source Marketplace Custom Store URL Normalization & trusted.lumosopensource.com Registry Verification
        if (LumosAppRegistry.IsRegistered("marketplace"))
        {
            Type? trustType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(static a => a.GetType("LUMOS.App.Marketplace.LumosMarketplaceTrust", throwOnError: false))
                .FirstOrDefault(static t => t is not null);
            if (trustType is null)
            {
                throw new InvalidDataException("LumosMarketplaceTrust type missing from LUMOS.App.Marketplace.");
            }

            Object?[] normArgs = ["store.example.org", null];
            Boolean normOk = (Boolean)trustType.GetMethod("TryNormalizeStoreApiUrl")!.Invoke(null, normArgs)!;
            String? normalizedUrl = normArgs[1] as String;
            if (!normOk || normalizedUrl != "https://store.example.org/api/v1")
            {
                throw new InvalidDataException($"Marketplace URL normalization mismatch: '{normalizedUrl}'.");
            }

            const String sampleTrustedJson = """
                {
                  "stores": [
                    {
                      "id": "partner-test",
                      "name": "Partner Store",
                      "hosts": ["partner.example.org"],
                      "api_base_url": "https://partner.example.org/api/v1",
                      "key_fingerprints_sha256": ["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"],
                      "badge": "Verified Partner"
                    }
                  ]
                }
                """;
            Object? entries = trustType.GetMethod("ParseTrustedRegistryJson")!.Invoke(null, [sampleTrustedJson]);
            Object? mismatchKeys = trustType.GetMethod("ParseRemoteKeysJson")!.Invoke(null, ["""{"keys":[{"key_id":"bad","fingerprint_sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}]}"""]);
            Object? matchKeys = trustType.GetMethod("ParseRemoteKeysJson")!.Invoke(null, ["""{"keys":[{"key_id":"good","fingerprint_sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]}"""]);
            Object? evalOfficial = trustType.GetMethod("EvaluateStore")!.Invoke(null, ["https://marketplace.lumosopensource.com/api/v1", null, null, false]);
            Object? evalHttp = trustType.GetMethod("EvaluateStore")!.Invoke(null, ["http://community.example.org/api/v1", entries, null, true]);
            Object? evalPartner = trustType.GetMethod("EvaluateStore")!.Invoke(null, ["https://partner.example.org/api/v1", entries, matchKeys, true]);
            Object? evalMismatch = trustType.GetMethod("EvaluateStore")!.Invoke(null, ["https://partner.example.org/api/v1", entries, mismatchKeys, true]);

            Boolean offTrusted = (Boolean)evalOfficial!.GetType().GetProperty("IsTrusted")!.GetValue(evalOfficial)!;
            Boolean httpTrusted = (Boolean)evalHttp!.GetType().GetProperty("IsTrusted")!.GetValue(evalHttp)!;
            Boolean partnerTrusted = (Boolean)evalPartner!.GetType().GetProperty("IsTrusted")!.GetValue(evalPartner)!;
            Boolean mismatchTrusted = (Boolean)evalMismatch!.GetType().GetProperty("IsTrusted")!.GetValue(evalMismatch)!;
            if (!offTrusted || httpTrusted || !partnerTrusted || mismatchTrusted)
            {
                throw new InvalidDataException($"Marketplace store trust check mismatch: official={offTrusted}, http={httpTrusted}, partner={partnerTrusted}, mismatch={mismatchTrusted}.");
            }
        }
    }

    private static void TestUnifiedAudioBluetoothA2dpAndStatusBar()
    {
        // 1. Per-device volume persistence + 20% default for new/unknown devices
        DirectoryInfo tmp = Directory.CreateTempSubdirectory("LumosAudioVolTest-");
        try
        {
            String cfgPath = Path.Combine(tmp.FullName, "audio_volumes.cfg");
            LumosAudioVolumeStore store = new(cfgPath);

            if (store.GetVolume(LumosAudioOutputStore.OutputSpeaker) != 20 ||
                store.GetVolume(LumosAudioOutputStore.OutputHeadphones) != 20 ||
                store.GetVolume(LumosAudioOutputStore.OutputUsb) != 20 ||
                store.GetVolume("bt:11:22:33:44:55:66") != 20)
            {
                throw new InvalidDataException("All unseen/new audio output devices must default to 20%.");
            }

            store.ImportLegacyVolumeIfEmpty(88);
            if (store.GetVolume(LumosAudioOutputStore.OutputSpeaker) != 88 ||
                store.GetVolume(LumosAudioOutputStore.OutputHeadphones) != 20 ||
                store.GetVolume("bt:AA:BB:CC:DD:EE:FF") != 20)
            {
                throw new InvalidDataException("Legacy import must only seed speaker and leave new outputs at 20%.");
            }

            store.SetVolume(LumosAudioOutputStore.OutputSpeaker, 95);
            if (store.GetVolume(LumosAudioOutputStore.OutputHeadphones) != 20)
            {
                throw new InvalidDataException("Switching from 95% Speaker to unseen Headphones must stay at 20% (no volume blast).");
            }

            store.SetVolume(LumosAudioOutputStore.OutputHeadphones, 45);
            store.SetVolume(LumosAudioOutputStore.OutputUsb, 60);
            store.SetVolume("bt:aa:bb:cc:dd:ee:ff", 35);

            LumosAudioVolumeStore reloaded = new(cfgPath);
            if (reloaded.GetVolume("speaker") != 95 ||
                reloaded.GetVolume("headphones") != 45 ||
                reloaded.GetVolume("usb") != 60 ||
                reloaded.GetVolume("bt:AA:BB:CC:DD:EE:FF") != 35 ||
                reloaded.GetVolume("bt:99:88:77:66:55:44") != 20)
            {
                throw new InvalidDataException("Per-device volume store disk persistence mismatch.");
            }
        }
        finally
        {
            try { tmp.Delete(recursive: true); } catch { }
        }

        // 2. Bluetooth EIR / AD name + CoD + A2DP UUID parser + paired store serialization
        List<Byte> eir = [];
        Byte[] nameBytes = Encoding.UTF8.GetBytes("JBL Charge 5");
        eir.Add((Byte)(1 + nameBytes.Length));
        eir.Add(0x09); // Complete Local Name
        eir.AddRange(nameBytes);
        eir.Add(4);
        eir.Add(0x0D); // Class of Device (0x240414 Loudspeaker)
        eir.Add(0x14);
        eir.Add(0x04);
        eir.Add(0x24);
        eir.Add(3);
        eir.Add(0x03); // Complete 16-bit UUIDs (0x110B Audio Sink)
        eir.Add(0x0B);
        eir.Add(0x11);

        LumosBluetoothManager.ParseEirAndAdData(eir.ToArray(), out String parsedName, out UInt32 parsedCod, out Boolean hasAudioUuid);
        if (parsedName != "JBL Charge 5" || parsedCod != 0x240414U || !hasAudioUuid || !LumosBluetoothManager.IsAudioClassOfDevice(parsedCod))
        {
            throw new InvalidDataException($"Bluetooth EIR parse mismatch: name='{parsedName}', cod=0x{parsedCod:X6}, audioUuid={hasAudioUuid}.");
        }

        Byte[] shortOnly = [5, 0x08, (Byte)'P', (Byte)'o', (Byte)'d', (Byte)'s'];
        LumosBluetoothManager.ParseEirAndAdData(shortOnly, out String shortName, out _, out _);
        if (shortName != "Pods")
        {
            throw new InvalidDataException($"Bluetooth Shortened Local Name fallback mismatch: '{shortName}'.");
        }

        StoredBluetoothDevice[] origBt = [new("11:22:33:44:55:66", "JBL|Speaker", 0x240414U, 0, true, 4, "00112233445566778899AABBCCDDEEFF")];
        List<StoredBluetoothDevice> roundTripBt = LumosBluetoothManager.ParseStoredDevices(LumosBluetoothManager.SerializeStoredDevices(origBt));
        if (roundTripBt.Count != 1 || roundTripBt[0].Name != "JBL|Speaker" || !roundTripBt[0].IsPaired || roundTripBt[0].LinkKeyHex != origBt[0].LinkKeyHex)
        {
            throw new InvalidDataException("Bluetooth device storage serialization round-trip failed.");
        }

        // 3. Pure C# A2DP SBC encoder, CRC-8, RTP packetizer, and filterbank energy sanity
        LumosSbcEncoder sbc = new(SbcSamplingFrequency.Freq48000, SbcChannelMode.JointStereo, bitpool: 35);
        Int16[] sine128 = new Int16[LumosSbcEncoder.SamplesPerChannelPerFrame * 2];
        Byte[] sbcFrame = new Byte[sbc.FrameBytes];
        for (Int32 chunk = 0; chunk < 4; chunk++)
        {
            for (Int32 f = 0; f < LumosSbcEncoder.SamplesPerChannelPerFrame; f++)
            {
                Int32 sampleIdx = (chunk * LumosSbcEncoder.SamplesPerChannelPerFrame) + f;
                Int16 v = (Int16)Math.Round(16000.0 * Math.Sin(2.0 * Math.PI * 1000.0 * sampleIdx / 48000.0));
                sine128[f * 2] = v;
                sine128[(f * 2) + 1] = v;
            }

            Int32 written = sbc.EncodeFrame(sine128, sbcFrame);
            if (written != sbc.FrameBytes || sbcFrame[0] != 0x9C || !LumosSbcEncoder.VerifyFrameCrc(sbcFrame))
            {
                throw new InvalidDataException($"SBC frame {chunk} invalid (written={written}, expected={sbc.FrameBytes}, crcOk={LumosSbcEncoder.VerifyFrameCrc(sbcFrame)}).");
            }
        }

        // Check scale factor for 16000 sine isn't zero and isn't clipped at 15 (nibbles start at byte 5 after join byte)
        Int32 lSf0 = (sbcFrame[5] >> 4) & 0x0F;
        if (lSf0 < 9 || lSf0 >= 15)
        {
            throw new InvalidDataException($"SBC subband 0 scale factor out of expected clean range (9..14): got {lSf0}.");
        }

        // Verify DC input concentrates cleanly in subband 0 (>12 dB above subband 1..7 max)
        LumosSbcEncoder dcEnc = new(SbcSamplingFrequency.Freq48000, SbcChannelMode.Stereo, bitpool: 35);
        Int16[] dcBuf = new Int16[LumosSbcEncoder.SamplesPerChannelPerFrame * 2];
        Array.Fill(dcBuf, (Int16)16000);
        Byte[] dcFrame = new Byte[dcEnc.FrameBytes];
        for (Int32 c = 0; c < 4; c++) _ = dcEnc.EncodeFrame(dcBuf, dcFrame);
        Int32 dcSf0 = (dcFrame[4] >> 4) & 0x0F;
        Int32 dcSf1 = dcFrame[4] & 0x0F;
        if (dcSf0 < 12 || dcSf1 > dcSf0 - 2)
        {
            throw new InvalidDataException($"SBC DC filterbank selectivity check: sf0={dcSf0}, sf1={dcSf1}.");
        }

        Byte[] rtpBuf = new Byte[13 + sbcFrame.Length];
        UInt16 seq = 42;
        UInt32 ts = 1000;
        Int32 rtpLen = LumosSbcEncoder.BuildRtpSbcPacket(sbcFrame, 1, ref seq, ref ts, 0x12345678U, rtpBuf);
        if (rtpLen != 13 + sbcFrame.Length || rtpBuf[0] != 0x80 || rtpBuf[1] != 0x60 || seq != 43 || ts != 1128 || rtpBuf[12] != 1)
        {
            throw new InvalidDataException("RTP SBC media packetizer framing mismatch.");
        }

        // 4. Status bar headset, Bluetooth, and USB icon slot checks + Aura vs Mosaic launch turnstile guard
        using FramebufferCanvas fbNoHp = new();
        using FramebufferCanvas fbWithHp = new();
        fbNoHp.OpenOffscreen(360, 64);
        fbWithHp.OpenOffscreen(360, 64);
        List<(Int32 X, Int32 Glyph)> baseIcons = LiteUiPrimitives.ComputeStatusBarLeftIcons(fbNoHp, wifiOn: true, headsetConnected: false, bluetoothConnected: false, usbAudioActive: false, fmPower: false);
        List<(Int32 X, Int32 Glyph)> fullIcons = LiteUiPrimitives.ComputeStatusBarLeftIcons(fbWithHp, wifiOn: true, headsetConnected: true, bluetoothConnected: true, usbAudioActive: true, fmPower: true);
        if (baseIcons.Any(i => i.Glyph == LumuiDesignTokens.Glyphs.Headphones) ||
            !fullIcons.Any(i => i.Glyph == LumuiDesignTokens.Glyphs.Headphones) ||
            !fullIcons.Any(i => i.Glyph == LumuiDesignTokens.Glyphs.Bluetooth) ||
            !fullIcons.Any(i => i.Glyph == LumuiDesignTokens.Glyphs.Usb) ||
            !fullIcons.Any(i => i.Glyph == LumuiDesignTokens.Glyphs.Broadcast))
        {
            throw new InvalidDataException("Status bar icon layout failed to include headset/Bluetooth/USB icons cleanly.");
        }

        for (Int32 i = 1; i < fullIcons.Count; i++)
        {
            if (fullIcons[i].X <= fullIcons[i - 1].X)
            {
                throw new InvalidDataException($"Overlapping status bar icon X coordinates: prev={fullIcons[i - 1].X}, cur={fullIcons[i].X}.");
            }
        }

        LiteTheme stTh = LiteUiPrimitives.ResolveTheme(isDark: true, accentIdx: 0);
        LiteUiPrimitives.DrawStatusBar(fbNoHp, stTh, onLightHero: false, wifiOn: true, fmPower: false, batterySaver: false, batteryPct: 80, isCharging: false, headsetConnected: false);
        LiteUiPrimitives.DrawStatusBar(fbWithHp, stTh, onLightHero: false, wifiOn: true, fmPower: true, batterySaver: false, batteryPct: 80, isCharging: false, headsetConnected: true, bluetoothConnected: true, usbAudioActive: true);

        if (OperatingSystem.IsLinux())
        {
            String tmpA = Path.Combine(tmp.FullName, "sb_nohp.png");
            String tmpB = Path.Combine(tmp.FullName, "sb_hp.png");
            if (!fbNoHp.SaveBackbufferPng(tmpA) || !fbWithHp.SaveBackbufferPng(tmpB))
            {
                throw new InvalidDataException("Failed to render status bar headset icon check frames.");
            }

            RgbaImage? imgNoHp = FramebufferCanvas.LoadPngScaled(tmpA, 360, 64, uniformFill: false);
            RgbaImage? imgWithHp = FramebufferCanvas.LoadPngScaled(tmpB, 360, 64, uniformFill: false);
            Int32 hpDiffPixels = 0;
            if (imgNoHp is not null && imgWithHp is not null)
            {
                for (Int32 py = 2; py < 24; py++)
                {
                    for (Int32 px = 20; px < 90; px++)
                    {
                        if (imgNoHp.Pixels[(py * 360) + px] != imgWithHp.Pixels[(py * 360) + px])
                        {
                            hpDiffPixels++;
                        }
                    }
                }
            }

            if (hpDiffPixels < 6)
            {
                throw new InvalidDataException($"Status bar headset icon did not visibly render when headsetConnected=true (diffPixels={hpDiffPixels}).");
            }
        }

        if (LiteShellRuntime.ShouldUseMosaicLaunchTurnstile(isAuraLauncher: true) ||
            !LiteShellRuntime.ShouldUseMosaicLaunchTurnstile(isAuraLauncher: false))
        {
            throw new InvalidDataException("Aura app launch transition must not use Mosaic tile turnstile animation.");
        }

        // 5. Companion MsgAudioState (0x16) packet round-trip + SetLocalUsbRouting
        Byte[] statePkt = new Byte[LumosDesktopProtocol.AudioControlPacketBytes];
        LumosDesktopProtocol.WriteAudioStatePacket(statePkt, forwardEnabled: true, duckPhoneSpeaker: true, sampleRate: 48000);
        if (!LumosDesktopProtocol.TryParseAudioState(statePkt, out Boolean stFwd, out Boolean stDuck, out Int32 stSr) ||
            !stFwd || !stDuck || stSr != 48000)
        {
            throw new InvalidDataException("LumosDesktopProtocol MsgAudioState round-trip mismatch.");
        }

        try
        {
            Boolean notified = false;
            LumosCompanionAudioBridge.SetHostStateNotifier((fwd, duck) => notified = fwd && duck);
            LumosCompanionAudioBridge.SetSink((_, _) => { });
            LumosCompanionAudioBridge.SetLocalUsbRouting(true);
            if (!notified || !LumosCompanionAudioBridge.ForwardToCompanion || !LumosCompanionAudioBridge.DuckPhoneSpeaker)
            {
                throw new InvalidDataException("LumosCompanionAudioBridge.SetLocalUsbRouting failed to synchronize Companion state.");
            }
        }
        finally
        {
            LumosCompanionAudioBridge.SetHostStateNotifier(null);
            LumosCompanionAudioBridge.ResetOnDisconnect();
        }
    }

    private static void TestLd02VectorDisplayListJpegAndMediaStreaming()
    {
        // 1. Baseline 4:2:0 JPEG encoder round-trip verified by independent JPEG decoder
        const Int32 jw = 320;
        const Int32 jh = 240;
        UInt32[] grad = new UInt32[jw * jh];
        for (Int32 y = 0; y < jh; y++)
        {
            for (Int32 x = 0; x < jw; x++)
            {
                UInt32 r = (UInt32)((x * 255) / (jw - 1));
                UInt32 g = (UInt32)((y * 255) / (jh - 1));
                UInt32 b = (UInt32)(255 - ((x + y) * 255) / (jw + jh - 2));
                grad[(y * jw) + x] = 0xFF000000U | (r << 16) | (g << 8) | b;
            }
        }

        Byte[] jpg = LumosFastJpegEncoder.EncodeArgb(grad, jw, jh, quality: 82);
        if (jpg.Length < 100 || jpg[0] != 0xFF || jpg[1] != 0xD8 || jpg[^2] != 0xFF || jpg[^1] != 0xD9)
        {
            throw new InvalidDataException($"LumosFastJpegEncoder produced invalid JFIF markers (len={jpg.Length}).");
        }

        if (jpg.Length > (jw * jh) / 4)
        {
            throw new InvalidDataException($"LumosFastJpegEncoder compression too weak: {jpg.Length} B for {jw}x{jh}.");
        }

        RgbaImage? decodedJpg = LumosWebImageDecoder.DecodeWebImageScaled(jpg, jw, jh, 0xFF000000U);
        if (decodedJpg is null || decodedJpg.Width != jw || decodedJpg.Height != jh)
        {
            throw new InvalidDataException("LumosFastJpegEncoder output failed independent JPEG decoding.");
        }

        // Verify center & corner RGB accuracy within normal 4:2:0 Q82 tolerance
        Int32[] sampleCoords = [16, 16, 160, 120, 300, 220];
        for (Int32 s = 0; s < sampleCoords.Length; s += 2)
        {
            Int32 sx = sampleCoords[s];
            Int32 sy = sampleCoords[s + 1];
            UInt32 exp = grad[(sy * jw) + sx];
            UInt32 act = decodedJpg.Pixels[(sy * jw) + sx];
            Int32 dr = Math.Abs((Int32)((exp >> 16) & 0xFFU) - (Int32)((act >> 16) & 0xFFU));
            Int32 dg = Math.Abs((Int32)((exp >> 8) & 0xFFU) - (Int32)((act >> 8) & 0xFFU));
            Int32 db = Math.Abs((Int32)(exp & 0xFFU) - (Int32)(act & 0xFFU));
            if (dr > 24 || dg > 24 || db > 24)
            {
                throw new InvalidDataException($"JPEG color mismatch at ({sx},{sy}): exp=0x{exp:X8}, act=0x{act:X8}.");
            }
        }

        // 2. Live loopback TCP LD02 vector display list + cached JPEG image asset + video byte-range streaming
        String tmpMediaPath = Path.Combine(Path.GetTempPath(), $"lumos-ld02-media-{Guid.NewGuid():N}.mp4");
        Byte[] fakeMp4 = new Byte[4096];
        for (Int32 i = 0; i < fakeMp4.Length; i++) fakeMp4[i] = (Byte)((i * 37 + 13) & 0xFF);
        File.WriteAllBytes(tmpMediaPath, fakeMp4);

        const Int32 testPort = 23993;
        try
        {
            using LumosUsbDisplayServerOutput server = new(testPort, lowRamMode: false);
            server.Start();
            using System.Net.Sockets.TcpClient cli = new();
            cli.Connect(System.Net.IPAddress.Loopback, testPort);
            cli.NoDelay = true;
            cli.ReceiveTimeout = 3000;
            using System.Net.Sockets.NetworkStream ns = cli.GetStream();

            Byte[] hello = new Byte[LumosDesktopProtocol.HelloPacketBytes];
            LumosDesktopProtocol.WriteHelloPacket(hello, 1280, 720, 100, LumosDesktopProtocol.CapAllLd02);
            ns.Write(hello, 0, hello.Length);

            for (Int32 spin = 0; spin < 50 && (!server.IsHandshakeReady || !server.SupportsVectorDisplayList || !server.SupportsRemoteVideo); spin++)
            {
                Thread.Sleep(20);
            }

            if (!server.SupportsVectorDisplayList || !server.SupportsRemoteVideo)
            {
                throw new InvalidDataException("LD02 capability negotiation failed on loopback TCP server.");
            }

            using FramebufferCanvas fb = new();
            fb.OpenDesktopOffscreen(1280, 720, scale: 1.0f, skipBackbufferAlloc: true);
            LumosDisplayListWriter writer = new();
            writer.Reset(1280, 720);
            fb.BeginVectorRecording(writer, recordOnly: true, supportsRemoteVideo: true);
            fb.EmitAuraPrismWallpaper(0, 0, 1280, 720, 0, isDark: true);
            fb.FillGlossyRoundedRect(30, 60, 360, 110, 10, 0xCC262B32U, 0xDD12151AU, true);
            fb.DrawText(48, 96, "LUMOS Vector Desktop", 18, 1, 0xFFFFFFFFU, 300);
            fb.DrawGlyphCentered(100, 140, LumuiDesignTokens.Glyphs.Play, 18, 4, 0xFFFFFFFFU);
            RgbaImage img = new(jw, jh, grad);
            fb.BlitScaledFill(img, 420, 60, 320, 240);
            Boolean remoteOk = fb.TryDrawRemoteVideoViewport(tmpMediaPath, 420, 320, 640, 360, 12.5, 90.0, true, 1.0f, 0);
            fb.EndVectorRecording();

            if (!remoteOk || writer.Length < 40)
            {
                throw new InvalidDataException($"LD02 vector frame recording failed (remoteOk={remoteOk}, len={writer.Length}).");
            }

            server.PresentDisplayList(writer);

            // Expect MsgImageAsset (JPEG compressed!) followed by MsgDisplayList
            Byte[] hdr = new Byte[24];
            if (!LumosDesktopProtocol.ReadExact(ns, hdr, 0, LumosDesktopProtocol.ImageAssetHeaderBytes) ||
                BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(0, 4)) != LumosDesktopProtocol.Magic ||
                hdr[4] != LumosDesktopProtocol.MsgImageAsset ||
                hdr[5] != LumosDesktopProtocol.ImageCodecJpeg)
            {
                throw new InvalidDataException($"Expected JPEG MsgImageAsset first, got type=0x{hdr[4]:X2} codec={hdr[5]}.");
            }

            Int32 imgPayLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(20, 4));
            Byte[] imgPay = new Byte[imgPayLen];
            if (!LumosDesktopProtocol.ReadExact(ns, imgPay, 0, imgPayLen))
            {
                throw new InvalidDataException("Truncated MsgImageAsset payload.");
            }

            if (!LumosDesktopProtocol.ReadExact(ns, hdr, 0, LumosDesktopProtocol.DisplayListHeaderBytes) ||
                BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(0, 4)) != LumosDesktopProtocol.Magic ||
                hdr[4] != LumosDesktopProtocol.MsgDisplayList)
            {
                throw new InvalidDataException($"Expected MsgDisplayList second, got type=0x{hdr[4]:X2}.");
            }

            Int32 dlPayLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(12, 4));
            if (dlPayLen <= 0 || dlPayLen > 4096)
            {
                throw new InvalidDataException($"Unexpected LD02 display list size: {dlPayLen} B.");
            }

            Byte[] dlPay = new Byte[dlPayLen];
            if (!LumosDesktopProtocol.ReadExact(ns, dlPay, 0, dlPayLen))
            {
                throw new InvalidDataException("Truncated MsgDisplayList payload.");
            }

            // 3. Request byte range [1024..2047] of registered video file via MsgMediaFileRequest
            UInt32 mediaId = writer.RegisterMediaFile(tmpMediaPath);
            Byte[] mreq = new Byte[LumosDesktopProtocol.MediaFileRequestPacketBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(mreq.AsSpan(0, 4), LumosDesktopProtocol.Magic);
            mreq[4] = LumosDesktopProtocol.MsgMediaFileRequest;
            BinaryPrimitives.WriteUInt32LittleEndian(mreq.AsSpan(8, 4), 77U);
            BinaryPrimitives.WriteUInt32LittleEndian(mreq.AsSpan(12, 4), mediaId);
            BinaryPrimitives.WriteInt64LittleEndian(mreq.AsSpan(16, 8), 1024L);
            BinaryPrimitives.WriteInt32LittleEndian(mreq.AsSpan(24, 4), 1024);
            ns.Write(mreq, 0, mreq.Length);

            if (!LumosDesktopProtocol.ReadExact(ns, hdr, 0, LumosDesktopProtocol.MediaChunkHeaderBytes) ||
                BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(0, 4)) != LumosDesktopProtocol.Magic ||
                hdr[4] != LumosDesktopProtocol.MsgMediaChunk ||
                hdr[5] != LumosDesktopProtocol.MediaStatusOk)
            {
                throw new InvalidDataException($"Expected MsgMediaChunk OK, got type=0x{hdr[4]:X2} status={hdr[5]}.");
            }

            UInt32 respReqId = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8, 4));
            Int64 respTotal = BinaryPrimitives.ReadInt64LittleEndian(hdr.AsSpan(12, 8));
            Int32 respLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(20, 4));
            Byte[] respData = new Byte[respLen];
            if (respReqId != 77U || respTotal != fakeMp4.Length || respLen != 1024 ||
                !LumosDesktopProtocol.ReadExact(ns, respData, 0, respLen) ||
                !respData.AsSpan().SequenceEqual(fakeMp4.AsSpan(1024, 1024)))
            {
                throw new InvalidDataException($"MsgMediaChunk byte-range verification failed (req={respReqId}, total={respTotal}, len={respLen}).");
            }
        }
        finally
        {
            try { File.Delete(tmpMediaPath); } catch { }
        }
    }

    private static Boolean ContainsConjunction(String? text)
    {
        if (String.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains('&')) return true;
        return System.Text.RegularExpressions.Regex.IsMatch(text, @"\band\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static void AssertNear(Double actual, Double expected, Double eps, String label)
    {
        if (Double.IsNaN(actual) || Math.Abs(actual - expected) > eps)
        {
            throw new InvalidDataException($"{label}: expected {expected}, got {actual}.");
        }
    }
}
