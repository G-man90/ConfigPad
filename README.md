# ConfigPad

A Windows app for changing what each control on your game controller does.

- Make any button act as another one, swap two buttons, or disable them.
- Use a stick as the D-pad or the other stick, flip it, disable it, or set how far you have to push.
- See what each control normally does next to what the game will get.
- Show Xbox (A B X Y) or PlayStation names.
- Save layouts under your own labels and switch between them, even while playing.

## Install

You need 64-bit Windows and the free [ViGEmBus driver](https://github.com/nefarius/ViGEmBus/releases), which lets ConfigPad give games a virtual Xbox 360 pad. If the driver is missing, the app shows a button that opens its download page.

Run `ConfigPad-Setup.msi` (from [Releases](https://github.com/G-man90/ConfigPad/releases), or build it as described below). It installs for your account only and adds desktop and Start menu shortcuts.

The setup file isn't signed, so Windows may warn that the publisher is unknown.

## Use

1. Open ConfigPad and press a button on your pad.
2. Click a control and choose what it should do.
3. Turn on **Remapping** and start your game. Keep ConfigPad open while you play.

If a game reacts to both your real pad and the virtual one, turn on Remapping and click **Game reacting to both pads?** in the app.

## Build

With the .NET 10 SDK installed:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This makes `dist\ConfigPad.exe` and `ConfigPad-Setup.msi`.

`dotnet run --project tests` runs the tests. They need ViGEmBus, because they create simulated pads.
