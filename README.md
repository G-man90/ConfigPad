# ConfigPad

A Windows app for changing what each control on your game controller does.

- Make any button act as another one, swap two buttons, or disable them.
- Use a stick as the D-pad or the other stick, flip it, disable it, or set how far you have to push.
- See what each control normally does next to what the game will get.
- Show Xbox (A B X Y) or PlayStation names.
- Give each controller its own layout, and use up to four at once.
- Save layouts under your own labels and switch between them, even while playing.

## Install

You need 64-bit Windows and the free [ViGEmBus driver](https://github.com/nefarius/ViGEmBus/releases), which lets ConfigPad give games a virtual Xbox 360 pad. If the driver is missing, the app shows a button that opens its download page.

Run `ConfigPad-Setup.msi` (from [Releases](https://github.com/G-man90/ConfigPad/releases), or build it as described below). It installs for your account only and adds desktop and Start menu shortcuts.

The setup file isn't signed, so Windows may warn that the publisher is unknown.

## Use

1. Open ConfigPad and press a button on your pad.
2. Click a control and choose what it should do.
3. Turn on **Remapping** and start your game. Keep ConfigPad open while you play.

## Stop games reading the real pad

ConfigPad gives the game a second, virtual pad. Many games also read the real one, so a disabled stick still moves or a button does two things. To prevent this, install the free [HidHide driver](https://github.com/nefarius/HidHide/releases/latest) and restart Windows if it asks. ConfigPad then hides your real pads from games while remapping is on, and shows them again when you turn it off.

- Turn on Remapping before you start the game. A game that is already open keeps its hold on the real pad until you restart it.
- If ConfigPad is closed by force while remapping, open it again to bring the real pads back.
- In Steam, turn off Steam Input for the game if buttons still look swapped.

## Several controllers

Each controller remembers its own layout. Choose the controller at the top left, then its layout next to it. With Remapping on, up to four controllers work at once, and each joins the game when you first press a button on it.

## Build

With the .NET 10 SDK installed:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This makes `dist\ConfigPad.exe` and `ConfigPad-Setup.msi`.

`dotnet run --project tests` runs the tests. They need ViGEmBus, because they create simulated pads.

## Release

Set the new version in `src/ConfigPad.csproj` and `setup/Package.wxs`, run the tests, then push a matching tag such as `v1.1.0`. GitHub builds the setup file and publishes it under Releases.
