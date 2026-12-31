using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace XGrid.Core.Xemu;

/// <summary>
/// Generates the <c>xemu.toml</c> the core is launched with. The output is the
/// whole configuration (never a delta over a user file), so a launch cannot
/// inherit state from a previous one.
/// </summary>
/// <remarks>
/// Key names and value types are taken from the core's own configuration
/// specification (<c>config_spec.yml</c>) and were verified against the
/// 0.8.139 binary: <c>sys.mem_limit</c> is the string enum <c>'64'</c> /
/// <c>'128'</c> / <c>'256'</c> (an integer is rejected as the wrong type), and
/// the core maps the enum explicitly to the guest RAM size in MB.
/// </remarks>
public static class XemuTomlWriter
{
    /// <summary>Builds the complete configuration document for a launch.</summary>
    /// <param name="settings">Validated launch settings.</param>
    /// <returns>The TOML text, newline-terminated.</returns>
    public static string Build(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var text = new StringBuilder(1024);
        text.Append("[general]\n");
        // The welcome overlay disables autostart; the shell owns configuration.
        text.Append("show_welcome = false\n");
        text.Append("skip_boot_anim = ").Append(Bool(settings.SkipBootAnimation)).Append('\n');
        AppendPath(text, "screenshot_dir", settings.ScreenshotDirectory);
        AppendPath(text, "shader_cache_dir", settings.ShaderCacheDirectory);
        text.Append('\n');

        // No update check: a launch must never touch the network for this.
        text.Append("[general.updates]\n");
        text.Append("check = false\n");
        text.Append('\n');

        text.Append("[display]\n");
        text.Append("renderer = '").Append(settings.Renderer).Append("'\n");
        text.Append("filtering = '").Append(settings.Filtering).Append("'\n");
        text.Append('\n');

        text.Append("[display.quality]\n");
        text.Append("surface_scale = ").Append(settings.SurfaceScale.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("fxaa = ").Append(Bool(settings.Fxaa)).Append('\n');
        text.Append("downsample = ").Append(settings.Downsample.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("aniso = ").Append(settings.Anisotropy.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (!string.IsNullOrEmpty(settings.ShaderPreset))
        {
            text.Append("shader_preset = ").Append(String(settings.ShaderPreset)).Append('\n');
        }
        if (!string.IsNullOrEmpty(settings.ShaderPresetParams))
        {
            text.Append("shader_preset_params = ").Append(String(settings.ShaderPresetParams)).Append('\n');
        }
        text.Append('\n');

        text.Append("[display.color]\n");
        text.Append("brightness = ").Append(settings.Brightness.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("contrast = ").Append(settings.Contrast.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("saturation = ").Append(settings.Saturation.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("gamma = ").Append(settings.Gamma.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append('\n');

        text.Append("[display.geometry]\n");
        text.Append("integer_scale = ").Append(Bool(settings.IntegerScale)).Append('\n');
        text.Append("overscan = ").Append(settings.Overscan.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("cropl = ").Append(settings.CropLeft.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("cropr = ").Append(settings.CropRight.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("cropt = ").Append(settings.CropTop.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("cropb = ").Append(settings.CropBottom.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append('\n');

        text.Append("[display.window]\n");
        text.Append("startup_size = '").Append(settings.StartupSize).Append("'\n");
        text.Append("last_width = ").Append(settings.WindowWidth.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("last_height = ").Append(settings.WindowHeight.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("vsync = ").Append(Bool(settings.VSync)).Append('\n');
        text.Append("fullscreen_on_startup = ").Append(Bool(settings.FullscreenOnStartup)).Append('\n');
        text.Append("fullscreen_exclusive = ").Append(Bool(settings.FullscreenExclusive)).Append('\n');
        text.Append('\n');

        text.Append("[display.ui]\n");
        text.Append("show_menubar = ").Append(Bool(settings.ShowMenuBar)).Append('\n');
        // The shell surfaces its own messages; core toasts would draw inside
        // the game window.
        text.Append("show_notifications = false\n");
        text.Append("fit = '").Append(settings.Fit).Append("'\n");
        text.Append("aspect_ratio = '").Append(settings.AspectRatio).Append("'\n");
        text.Append('\n');

        if (!string.IsNullOrWhiteSpace(settings.PreferredVulkanDevice))
        {
            text.Append("[display.vulkan]\n");
            text.Append("preferred_physical_device = ")
                .Append(String(settings.PreferredVulkanDevice)).Append('\n');
            text.Append('\n');
        }

        text.Append("[perf]\n");
        text.Append("hard_fpu = ").Append(Bool(settings.HardFpu)).Append('\n');
        text.Append("cache_shaders = ").Append(Bool(settings.CacheShaders)).Append('\n');
        text.Append("cpu_clock = '").Append(XemuCpuClock.Normalize(settings.CpuClock)).Append("'\n");
        text.Append('\n');

        // Bind the core's keyboard controller to port 1 when the shell supplies
        // the pad. The core only binds a controller whose device id matches the
        // port's binding (`port1`), and the shell's sink then replaces that
        // controller's state. Each port's driver selects the emulated USB XID
        // device (gamepad, wheel, light gun or Steel Battalion controller).
        if (!settings.InputAutoBind)
        {
            // A Chihiro cabinet reads its controls through the JVS/drive
            // board. Clear the Xbox pad bindings as well as auto-bind: a saved
            // pad GUID could otherwise claim the same USB port as a cabinet
            // device.
            text.Append("[input]\n");
            text.Append("auto_bind = false\n");
            text.Append('\n');
            text.Append("[input.bindings]\n");
            for (int port = 1; port <= 4; port++)
            {
                text.Append("port").Append(port).Append(" = ''\n");
                text.Append("port").Append(port).Append("_driver = ''\n");
            }

            text.Append('\n');
        }
        else if (!string.IsNullOrWhiteSpace(settings.InputSinkName))
        {
            string[] controllerKinds = XemuControllerKinds.NormalizePorts(settings.ControllerKinds);
            text.Append("[input.bindings]\n");
            text.Append("port1 = 'keyboard'\n");
            for (int port = 0; port < controllerKinds.Length; port++)
            {
                text.Append("port").Append(port + 1).Append("_driver = '")
                    .Append(XemuControllerKinds.DriverName(controllerKinds[port]))
                    .Append("'\n");
            }

            text.Append('\n');
        }

        string[] memoryCards = settings.MemoryCards;
        bool hasCommunicator = settings.CommunicatorSlot >= 0
            && settings.CommunicatorSlot < XemuLaunchSettings.MemoryCardSlotCount;
        if (hasCommunicator
            || memoryCards.Any(static path => !string.IsNullOrWhiteSpace(path)))
        {
            for (int player = 0; player < 4; player++)
            {
                text.Append("[input.peripherals.port")
                    .Append(player + 1)
                    .Append("]\n");
                for (int slot = 0; slot < 2; slot++)
                {
                    int index = (player * 2) + slot;
                    string path = index < memoryCards.Length
                        ? memoryCards[index]
                        : string.Empty;
                    bool card = !string.IsNullOrWhiteSpace(path);
                    bool communicator = !card && hasCommunicator
                        && settings.CommunicatorSlot == index;
                    int peripheralType = card ? 1 : communicator ? 2 : 0;
                    text.Append("peripheral_type_").Append(slot).Append(" = ")
                        .Append(peripheralType).Append('\n');
                    text.Append("peripheral_param_").Append(slot).Append(" = ")
                        .Append(String(card ? path : string.Empty)).Append('\n');
                }

                text.Append('\n');
            }
        }

        text.Append("[audio]\n");
        text.Append("use_dsp = ").Append(Bool(settings.AudioDsp)).Append('\n');
        text.Append("use_dsp_jit = ").Append(Bool(settings.AudioDspJit)).Append('\n');
        text.Append("hrtf = ").Append(Bool(settings.Hrtf)).Append('\n');
        text.Append("surround = ").Append(Bool(settings.AudioSurround)).Append('\n');
        text.Append("volume_limit = ")
            .Append(settings.VolumeLimit.ToString("0.###", CultureInfo.InvariantCulture))
            .Append('\n');
        text.Append('\n');

        text.Append("[audio.vp]\n");
        text.Append("num_workers = ").Append(settings.VoiceWorkers.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append('\n');

        text.Append("[audio.xblc]\n");
        text.Append("microphone = ").Append(Bool(settings.CommunicatorMicrophoneEnabled)).Append('\n');
        text.Append("microphone_gain = ")
            .Append(settings.CommunicatorMicrophoneGain.ToString("0.###", CultureInfo.InvariantCulture))
            .Append('\n');
        text.Append("earpiece = ").Append(Bool(settings.CommunicatorEarpieceEnabled)).Append('\n');
        text.Append("earpiece_gain = ")
            .Append(settings.CommunicatorEarpieceGain.ToString("0.###", CultureInfo.InvariantCulture))
            .Append('\n');
        text.Append('\n');

        text.Append("[sys]\n");
        text.Append("default_machine = '").Append(settings.Machine).Append("'\n");
        text.Append("mem_limit = '")
            .Append(settings.RamMb.ToString(CultureInfo.InvariantCulture))
            .Append("'\n");
        text.Append("avpack = '").Append(settings.AvPack).Append("'\n");
        text.Append('\n');

        text.Append("[sys.eeprom]\n");
        text.Append("region = '").Append(settings.EepromRegion).Append("'\n");
        text.Append("language = '").Append(settings.EepromLanguage).Append("'\n");
        text.Append("video_standard = '").Append(settings.EepromVideoStandard).Append("'\n");
        text.Append("video_aspect = '").Append(settings.EepromVideoAspect).Append("'\n");
        text.Append("video_480p = '").Append(settings.EepromVideo480p).Append("'\n");
        text.Append("video_720p = '").Append(settings.EepromVideo720p).Append("'\n");
        text.Append("video_1080i = '").Append(settings.EepromVideo1080i).Append("'\n");
        text.Append("video_pal60 = '").Append(settings.EepromVideoPal60).Append("'\n");
        text.Append("audio_mode = '").Append(settings.EepromAudioMode).Append("'\n");
        text.Append("audio_ac3 = '").Append(settings.EepromAudioAc3).Append("'\n");
        text.Append("audio_dts = '").Append(settings.EepromAudioDts).Append("'\n");
        text.Append("dvd_region = '").Append(settings.EepromDvdRegion).Append("'\n");
        text.Append('\n');

        text.Append("[sys.files]\n");
        AppendPath(text, "bootrom_path", settings.BootRomPath);
        AppendPath(text, "flashrom_path", settings.FlashRomPath);
        AppendPath(text, "eeprom_path", settings.EepromPath);
        AppendPath(text, "hdd_path", settings.HddPath);
        text.Append("hdd_format = '").Append(settings.HddFormat).Append("'\n");
        AppendPath(text, "dvd_path", settings.DvdPath);
        AppendPath(text, "snapshot_store_path", settings.SnapshotStorePath);
        if (settings.IsChihiro)
        {
            text.Append('\n');
            text.Append("[chihiro.roms]\n");
            AppendPath(text, "bios_path", settings.ChihiroBiosPath);
            AppendPath(text, "mediaboard_path", settings.ChihiroMediaboardPath);
            AppendPath(text, "ic10_path", settings.ChihiroIc10Path);
            AppendPath(text, "ic11_path", settings.ChihiroIc11Path);
            AppendPath(text, "pc20_path", settings.ChihiroPc20Path);
            if (!string.IsNullOrWhiteSpace(settings.ChihiroNetFirmwarePath))
            {
                AppendPath(text, "net_firmware_path", settings.ChihiroNetFirmwarePath);
            }

            AppendPath(text, "disc_key_path", settings.ChihiroDiscKeyPath);

            AppendPath(text, "snapshot_store_path", settings.ChihiroSnapshotStorePath);

            ChihiroCardReaderSettings cards = settings.ChihiroCardReader;
            text.Append('\n');
            text.Append("[chihiro.card_reader]\n");
            text.Append("enable = ").Append(Bool(cards.Enabled)).Append('\n');

            text.Append('\n');
            text.Append("[chihiro.card_reader.hw210]\n");
            AppendPath(text, "slot1", cards.Hw210Slot1);
            AppendPath(text, "slot2", cards.Hw210Slot2);
            AppendPath(text, "gundam", cards.Hw210Gundam);

            text.Append('\n');
            text.Append("[chihiro.card_reader.crp1231]\n");
            AppendPath(text, "mt1", cards.Crp1231Mt1);
            AppendPath(text, "mt2", cards.Crp1231Mt2);

            ChihiroJvsSettings jvs = settings.ChihiroJvs;
            text.Append('\n');
            text.Append("[chihiro.jvs]\n");
            text.Append("profile = '").Append(jvs.Profile).Append("'\n");
            AppendInt(text, "start", jvs.Start);
            AppendInt(text, "service", jvs.Service);
            AppendInt(text, "coin", jvs.Coin);
            AppendInt(text, "test", jvs.Test);
            AppendInt(text, "card_in", jvs.CardIn);
            AppendInt(text, "steer_left", jvs.SteerLeft);
            AppendInt(text, "steer_right", jvs.SteerRight);
            AppendInt(text, "gas", jvs.Gas);
            AppendInt(text, "brake", jvs.Brake);
            AppendInt(text, "gear_up", jvs.GearUp);
            AppendInt(text, "gear_down", jvs.GearDown);

            text.Append('\n');
            text.Append("[chihiro.jvs.hotd3]\n");
            AppendInt(text, "trigger", jvs.Hotd3Trigger);
            AppendInt(text, "body_button", jvs.Hotd3Body);

            text.Append('\n');
            text.Append("[chihiro.jvs.vc3]\n");
            AppendInt(text, "trigger", jvs.Vc3Trigger);
            AppendInt(text, "body_button", jvs.Vc3Body);
            AppendInt(text, "pedal", jvs.Vc3Pedal);

            text.Append('\n');
            text.Append("[chihiro.jvs.gs]\n");
            AppendInt(text, "trigger", jvs.GsTrigger);
            AppendInt(text, "body_button", jvs.GsBody);
            AppendInt(text, "change", jvs.GsChange);

            text.Append('\n');
            text.Append("[chihiro.jvs.gundam]\n");
            AppendInt(text, "l_up", jvs.GundamLUp);
            AppendInt(text, "l_down", jvs.GundamLDown);
            AppendInt(text, "l_left", jvs.GundamLLeft);
            AppendInt(text, "l_right", jvs.GundamLRight);
            AppendInt(text, "l_trigger", jvs.GundamLTrigger);
            AppendInt(text, "l_button", jvs.GundamLButton);
            AppendInt(text, "r_up", jvs.GundamRUp);
            AppendInt(text, "r_down", jvs.GundamRDown);
            AppendInt(text, "r_left", jvs.GundamRLeft);
            AppendInt(text, "r_right", jvs.GundamRRight);
            AppendInt(text, "r_trigger", jvs.GundamRTrigger);
            AppendInt(text, "r_button", jvs.GundamRButton);
            AppendInt(text, "pedal", jvs.GundamPedal);

            ChihiroJvsP2Settings p2 = settings.ChihiroJvsP2;
            text.Append('\n');
            text.Append("[chihiro.jvs_p2]\n");
            AppendInt(text, "start", p2.Start);
            AppendInt(text, "coin", p2.Coin);
            AppendInt(text, "card_in", p2.CardIn);
            AppendInt(text, "aim_left", p2.AimLeft);
            AppendInt(text, "aim_right", p2.AimRight);
            AppendInt(text, "aim_up", p2.AimUp);
            AppendInt(text, "aim_down", p2.AimDown);
            AppendInt(text, "aim_speed", p2.AimSpeed);
            AppendInt(text, "hotd3_trigger", p2.Hotd3Trigger);
            AppendInt(text, "hotd3_body_button", p2.Hotd3Body);
            AppendInt(text, "vc3_trigger", p2.Vc3Trigger);
            AppendInt(text, "vc3_body_button", p2.Vc3Body);
            AppendInt(text, "vc3_pedal", p2.Vc3Pedal);
            AppendInt(text, "vc3_reload", p2.Vc3Reload);
            AppendInt(text, "gs_trigger", p2.GsTrigger);
            AppendInt(text, "gs_body_button", p2.GsBody);
            AppendInt(text, "gs_change", p2.GsChange);
            AppendInt(text, "gs_reload", p2.GsReload);

            text.Append('\n');
            text.Append("[chihiro.settings]\n");
            text.Append("freeplay = ").Append(Bool(settings.ChihiroFreePlay)).Append('\n');
            text.Append("region = '").Append(settings.ChihiroRegion).Append("'\n");
            text.Append("dimm_size = '").Append(settings.ChihiroDimmSize).Append("'\n");
            text.Append("board_type = '").Append(settings.ChihiroBoardType).Append("'\n");
            text.Append("force_feedback = ").Append(Bool(settings.ChihiroForceFeedback)).Append('\n');
            AppendInt(text, "ffb_strength", settings.ChihiroFfbStrength);
            text.Append("ffb_invert = ").Append(Bool(settings.ChihiroFfbInvert)).Append('\n');
            AppendInt(text, "wheel_weight", settings.ChihiroWheelWeight);
            text.Append("wheel_autocenter = ").Append(Bool(settings.ChihiroWheelAutocenter)).Append('\n');
            AppendInt(text, "wheel_autocenter_strength", settings.ChihiroWheelAutocenterStrength);
            text.Append("pointer_devices = ").Append(Bool(settings.ChihiroPointerDevices)).Append('\n');
            text.Append("pointer_p1 = ").Append(String(settings.ChihiroPointerP1)).Append('\n');
            text.Append("pointer_p2 = ").Append(String(settings.ChihiroPointerP2)).Append('\n');

            ChihiroGamepadSettings gamepad = settings.ChihiroGamepad;
            text.Append('\n');
            text.Append("[chihiro.gamepad]\n");
            AppendInt(text, "p1", gamepad.Player1);
            AppendInt(text, "p2", gamepad.Player2);
            AppendInt(text, "deadzone", gamepad.DeadZonePercent);
            AppendInt(text, "aim_deadzone", gamepad.AimDeadZonePercent);
            AppendInt(text, "trigger_threshold", gamepad.TriggerThresholdPercent);
            AppendInt(text, "start", gamepad.Start);
            AppendInt(text, "service", gamepad.Service);
            AppendInt(text, "coin", gamepad.Coin);
            AppendInt(text, "test", gamepad.Test);
            AppendInt(text, "trigger", gamepad.Trigger);
            AppendInt(text, "body", gamepad.Body);
            AppendInt(text, "change", gamepad.Change);
            AppendInt(text, "reload", gamepad.Reload);
            AppendInt(text, "card", gamepad.Card);
            AppendInt(text, "view", gamepad.View);
            AppendInt(text, "gear_up", gamepad.GearUp);
            AppendInt(text, "gear_down", gamepad.GearDown);
            AppendInt(text, "grab_left", gamepad.GrabLeft);
            AppendInt(text, "grab_right", gamepad.GrabRight);
            AppendInt(text, "board_front", gamepad.BoardFront);
            AppendInt(text, "board_rear", gamepad.BoardRear);
            AppendInt(text, "l_trigger", gamepad.LeftTrigger);
            AppendInt(text, "l_button", gamepad.LeftButton);
            AppendInt(text, "r_trigger", gamepad.RightTrigger);
            AppendInt(text, "r_button", gamepad.RightButton);
            AppendInt(text, "pedal", gamepad.Pedal);

            if (settings.ChihiroLinkEnabled)
            {
                text.Append('\n');
                text.Append("[chihiro.link]\n");
                text.Append("enable = true\n");
                text.Append("cabinets = ")
                    .Append(settings.ChihiroLinkCabinets.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
                text.Append("cabinet = ")
                    .Append(settings.ChihiroLinkCabinet.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
                if (!string.IsNullOrWhiteSpace(settings.ChihiroLinkHost))
                {
                    text.Append("host = ").Append(String(settings.ChihiroLinkHost)).Append('\n');
                }

                text.Append("port = ")
                    .Append(settings.ChihiroLinkPort.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }

        if (settings.NetplayEnabled)
        {
            // Network play replaces the core's user-mode NAT with a raw
            // Ethernet tunnel to the shell's local bridge. The bridge owns
            // DHCP, NAT traversal and the lobby relay, so the guest still sees
            // a normal Xbox NIC.
            text.Append('\n');
            text.Append("[net]\n");
            text.Append("enable = true\n");
            text.Append("backend = 'udp'\n");
            text.Append('\n');
            text.Append("[net.udp]\n");
            text.Append("bind_addr = '127.0.0.1:")
                .Append(settings.NetplayBindPort.ToString(CultureInfo.InvariantCulture))
                .Append("'\n");
            text.Append("remote_addr = '127.0.0.1:")
                .Append(settings.NetplayBridgePort.ToString(CultureInfo.InvariantCulture))
                .Append("'\n");
        }
        else if (string.Equals(
                     settings.NetworkProfile,
                     XemuLaunchSettings.NetworkProfileLan,
                     StringComparison.Ordinal))
        {
            // The LAN adapter profile bridges the guest NIC through a host
            // pcap adapter, matching the upstream LAN play path.
            text.Append('\n');
            text.Append("[net]\n");
            text.Append("enable = true\n");
            text.Append("backend = 'pcap'\n");
            text.Append('\n');
            text.Append("[net.pcap]\n");
            text.Append("netif = ").Append(String(settings.PcapInterface)).Append('\n');
        }
        else if (string.Equals(
                     settings.NetworkProfile,
                     XemuLaunchSettings.NetworkProfileInsignia,
                     StringComparison.Ordinal)
                 || settings.NatForwardPorts.Count > 0)
        {
            // Insignia and port forwarding use the core's user-mode NAT with an
            // explicit resolver when the Insignia profile is active. The core
            // hands that resolver to the guest by DHCP and forwards DNS to it
            // directly rather than the host resolver.
            text.Append('\n');
            text.Append("[net]\n");
            text.Append("enable = true\n");
            text.Append("backend = 'nat'\n");
            text.Append('\n');
            if (!string.IsNullOrWhiteSpace(settings.NetworkDns))
            {
                text.Append("[net.nat]\n");
                text.Append("dns = ").Append(String(settings.NetworkDns)).Append('\n');
            }

            foreach (XemuPortForward forward in settings.NatForwardPorts)
            {
                text.Append('\n');
                text.Append("[[net.nat.forward_ports]]\n");
                text.Append("host = ")
                    .Append(forward.HostPort.ToString(CultureInfo.InvariantCulture)).Append('\n');
                text.Append("guest = ")
                    .Append(forward.GuestPort.ToString(CultureInfo.InvariantCulture)).Append('\n');
                text.Append("protocol = '").Append(forward.Protocol).Append("'\n");
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Renders a TOML string. Literal (single-quoted) form is preferred because
    /// Windows paths contain backslashes, which a basic string would require us
    /// to escape; values that cannot be literal use the basic form.
    /// </summary>
    /// <param name="value">The value to render.</param>
    /// <returns>A TOML string token.</returns>
    internal static string String(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.AsSpan().IndexOfAny("'\n\r\0") < 0)
        {
            return "'" + value + "'";
        }

        var text = new StringBuilder(value.Length + 8);
        text.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\':
                    text.Append("\\\\");
                    break;
                case '"':
                    text.Append("\\\"");
                    break;
                case '\n':
                    text.Append("\\n");
                    break;
                case '\r':
                    text.Append("\\r");
                    break;
                case '\t':
                    text.Append("\\t");
                    break;
                default:
                    if (c < 0x20 || c == 0x7F)
                    {
                        text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        text.Append(c);
                    }

                    break;
            }
        }

        text.Append('"');
        return text.ToString();
    }

    private static void AppendPath(StringBuilder text, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        text.Append(key).Append(" = ").Append(String(value)).Append('\n');
    }

    private static void AppendInt(StringBuilder text, string key, int value)
    {
        text.Append(key).Append(" = ")
            .Append(value.ToString(CultureInfo.InvariantCulture))
            .Append('\n');
    }

    private static string Bool(bool value)
    {
        return value ? "true" : "false";
    }
}
