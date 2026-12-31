# Pine3 Light Control — Home Assistant integration

One integration for two kinds of device, each set up on its own:

- **SP110E / SP105E** Bluetooth LED controllers.
- A **PC running Pine3 Light Control** (0.9.0 or later): its Radeon logo and Corsair memory
  become lights in Home Assistant. See [PC lights](#pc-lights).

The internal name is still `sp110e`, so controllers added before 0.3.0 keep working unchanged.

## SP110E

Controls Sperll **SP110E / SP105E** Bluetooth LED controllers (the ones used by the
**LED Hue** phone app) from Home Assistant, through Home Assistant's own Bluetooth:
the host's adapter or any **ESPHome Bluetooth proxy**.

Made for Pine3 Light Control: once the strip is a light in Home Assistant, the Windows
app controls it from its Home Assistant page. That also works on PCs whose Bluetooth
stack can't talk to these controllers.

## What you get

- A **light** with on/off, brightness, RGB color and 122 effects ("Static", "Auto",
  "Effect 1"–"Effect 120").
- **Effect speed** (0–255), plus a **White channel** on RGBW strips.
- Automatic discovery: Home Assistant shows "SP110E discovered" by itself.

## Install (HACS)

1. HACS → ⋮ → **Custom repositories** → add
   `https://github.com/pinheirofilipem-ux/pine3-lightcontrol`, type **Integration**.
2. Search for **Pine3 Light Control** in HACS, download it, and **restart** Home Assistant.
3. Settings → Devices & services: accept the discovered **SP110E**, or
   **Add integration → Pine3 Light Control (SP110E + PC)**.

Manual install: copy `custom_components/sp110e` into your Home Assistant
`config/custom_components/` folder and restart.

## PC lights

1. In Pine3 Light Control → **Home Assistant**, connect, then tick **Show this PC's graphics
   card and memory lights in Home Assistant**.
2. In Home Assistant → Settings → Devices & services, add the discovered **PC**.

- It uses the app's own connection and token: no broker, no open ports.
- The lights are available while the app is running (the tray is enough) and unavailable otherwise.
- A PC that starts Windows and Linux keeps the same entities if both use the same **PC name**.
- Connecting sends nothing to the hardware; only a command from Home Assistant does.
- The mouse and keyboard aren't shared.

## SP110E notes

- The controller accepts **one connection at a time**. The integration connects
  when it needs to and disconnects after 60 s without commands, so the LED Hue app
  keeps working in between.
- State is read when it starts, after each command, and every 10 minutes.
- If the controller loses power (for example it's powered from the PC's USB and the
  PC is off), the light shows as unavailable. As soon as the controller advertises
  again the integration reconnects by itself and the light comes back, with no
  reload needed. This also works if Home Assistant starts while it's off.
- Range matters. If the light becomes unavailable or slow, put an ESP32 running
  ESPHome with `bluetooth_proxy:` (active connections enabled) near the controller.
  The integration uses it automatically.
- The LED chip, color order and number of LEDs are set with the LED Hue app or
  from Pine3 Light Control's Bluetooth page. This integration doesn't change them.

## Protocol

GATT service `FFE0`, characteristic `FFE1` (write + notify). 4-byte commands
`[d0, d1, d2, cmd]`. The full table is in the main README. The controller
*advertises* service `FFB0`, but its GATT table contains `FFE0`/`FFE1`.
