![RoundedTB](https://cdn.discordapp.com/attachments/272509873479221249/891555515799318568/unknown.png)

# RoundedTB
#### Add margins, rounded corners and segments to your taskbars!

> **About this fork** — the upstream project was archived in 2023 and its dynamic mode stopped working on
> Windows 11 22H2 and later. This fork brings it up to date with current Windows 11 (tested on 25H2, build 26200)
> and adds a **macOS Dock mode**.
>
> **What changed**
> - **Works on Windows 11 22H2 / 23H2 / 24H2 / 25H2.** The new XAML taskbar no longer moves the old Win32
>   `MSTaskSwWClass` window with the app buttons (its rect goes stale), so dynamic mode cut off icons or did nothing.
>   RoundedTB now reads the real positions of the Start button, app buttons, widgets and tray through UI Automation
>   (`ModernTaskbar.cs`), on the main taskbar and on secondary monitors.
> - **macOS Dock mode.** Tick *macOS Dock mode* in the settings window, then press *Apply*. The taskbar gets centred
>   and trimmed into one floating, rounded "dock" around your apps, on every monitor, and it grows or shrinks as apps
>   open and close. Windows doesn't let the clock/tray be moved next to the apps, so the tray is hidden and slides
>   back in while the mouse is over its corner. Press <kbd>Win</kbd>+<kbd>F2</kbd> to keep it pinned. Combine it with
>   *Auto-hide: Always hide* to make the dock fade in at the bottom edge. Every value can still be tweaked per segment.
> - **Control Center.** Tick *Control Center next to the dock* (the Dock preset turns it on). A small pill to the
>   right of the dock on the main monitor, in the taskbar's colour, with two buttons:
>   - **Sound:** volume slider, mute, and every output device. Click one to make it the default for all apps.
>   - **Bluetooth:** radio on/off and paired devices with their connection state. Headphones and speakers get a
>     *Connect* / *Disconnect* button. It sends the Bluetooth audio driver the same request as *Connect* in
>     the classic Sound control panel. Other devices (mice, keyboards, controllers) connect by themselves when switched on.
>
>   The pill and the anti-aliased corner overlays hide while a fullscreen app (game, video, slideshow) covers the
>   monitor.
> - Launching RoundedTB yourself opens the settings window. Windows 11 hides new tray icons in the `^` overflow, so
>   this used to look like nothing happened. Runs from the startup shortcut stay in the background.
> - **Start with Windows** is a checkbox in the settings window now (top right of the taskbar preview), not only in
>   the tray icon's right-click menu. It adds a shortcut to your Startup folder that runs RoundedTB in the background.
> - **Tray icon you can see.** It used to be a white glyph whatever the theme, nearly invisible on a light taskbar.
>   It now follows the taskbar's light/dark theme, at the size the taskbar's scaling asks for, and RoundedTB asks
>   Windows once to show it on the taskbar instead of behind `^`. If you hide or show it yourself in *Settings >
>   Personalisation > Taskbar > Other system tray icons*, that choice is kept. It also comes back when Explorer
>   restarts, which it didn't before.
> - **Watches the taskbar instead of polling it.** Reading the taskbar layout through UI Automation costs CPU in
>   RoundedTB and in explorer, and it used to happen 10 times a second. Now Windows tells RoundedTB when an app
>   window opens, closes or moves between virtual desktops, and the layout is read quickly only then, until it
>   settles. Otherwise it's read once a second, for the changes Windows doesn't announce (tray icons, a wider clock).
>   Nothing is redrawn unless something changed. On the test machine RoundedTB went from ~2.4% to ~0.7% of one core.
> - "Show tray/widgets on hover" now keeps state per taskbar and only redraws when it changes. It used to flip-flop
>   with two or more monitors and redraw constantly.
> - **Anti-aliased corners.** Window regions are 1-bit, which is why rounded taskbars always looked jagged.
>   The region now keeps only the fully covered pixels, and a click-through overlay paints the edge pixels in the
>   taskbar's colour at partial alpha. The colour is re-sampled every ~2 s, so theme and wallpaper changes are picked
>   up; only the corners (and the Control Center) are repainted then, not the whole dock. Set
>   `"DisableCornerSmoothing": true` in `rtb.json` to turn it off.
> - No more jump on the right-hand side when opening the hidden-icons `^` flyout: tray size changes are only
>   followed once they've settled, and the region is only re-applied when it actually changed.
> - Dock preset floats 2px: Windows draws the running-app indicator ~5px above the bottom of the 48px taskbar, and
>   24H2+ can't make the taskbar taller, so bigger bottom margins crop that indicator.
> - If explorer drops the taskbar region (theme or DPI changes), RoundedTB now applies it again.
> - Fixes: crash when loading settings from older releases (R3.x); secondary taskbars reading the main taskbar's
>   tray position; logging to `%LOCALAPPDATA%\rtb.log` re-enabled.
> - Builds on **.NET 8** with the plain .NET SDK (`dotnet build`), with no Visual Studio, COM interop or MSBuild-only
>   steps.
>
> **Build:** `dotnet publish RoundedTB/RoundedTB.csproj -c Release -r win-x64 --self-contained false -o out`
> (requires the .NET 8 SDK or newer; running it needs the .NET 8 Desktop Runtime).
>
> **Limits:** Windows only lets RoundedTB clip the taskbar, not redraw it. Dock-style icon magnification and moving the
> clock next to the apps or to the top of the screen are not possible this way.

![image](https://user-images.githubusercontent.com/31840547/134795141-76349eaf-12da-40f8-b2a0-d7b7c268d152.png)


## How do I get it?
The easiest way to download RoundedTB is from the [Microsoft Store](https://www.microsoft.com/store/productId/9MTFTXSJ9M7F). You can also download the latest version from the Releases tab, unzip it and run `RoundedTB.exe`. If you're a madman, you can compile it yourself or check out the latest [Canary build](https://nightly.link/torchgm/RoundedTB/workflows/ci/master/rtb-artifacts.zip) (note these can be very unfinished, buggy and unstable).

## To use
### Basic options
The simplest way to use RoundedTB is by simply entering a margin and corner radius.
 - **Margin** - controls how many pixels to remove from each side of the taskbar, creating a margin around it that you can see and click through.
 -  **Corner Radius** - adjusts how round the corners of the taskbar should be.

### Advanced options
The advanced options allow for further customisation, at the cost of some user-friendliness.
- **Independent Margins** - in the advanced settings, a <kbd>...</kbd> button appears on the margin box. Click it to enable independent margins, which allow you to specify the margin for each side of the taskbar. You can also use negative values to hide the rounded corners for some sides, allowing you to "attach" the taskbar to different sides of the monitor.
- **Dynamic Mode (Windows 11)** - dynamic mode automatically resizes the taskbars to accommodate the number of icons in it, making the taskbar behave similarly to macOS' Dock.
- **Split Mode (Windows 10)** - split mode is a simplified version of dynamic mode for Windows 10. Due to a more limited taskbar, dynamically resizing the taskbar isn't possible. However after some setup, split mode allows you to separate the taskbar from the system tray and resize it at will. I admit it's certainly not as cool as dynamic mode but for now it's better than nothing 🥺. For info on setting up, see the bottom of this readme.
- **Show System Tray** - this toggles whether or not the system tray, clock etc. is displayed in dynamic/split mode. It can be toggled at any time by pressing <kbd>Win</kbd>+<kbd>F2</kbd>.
- **TranslucentTB Compatibility** - due to a bug in Windows, apps that alter the composition of the taskbar don't allow RoundedTB's changes to show up automatically. Whilst I'm currently not aware of a fix, I've worked closely with [Sylveon](https://github.com/sylveon) to enable some level of compatibility between [TranslucentTB](https://github.com/TranslucentTB/TranslucentTB) and RoundedTB. This is experimental and *will* flicker slightly. It requires TranslucentTB version 2021.5 to function.
- **About RoundedTB** - provides information about the current version of RoundedTB. The "Debug" section lets you open the config and log files.







## Known issues
 - Auto-hiding is still incredibly experimental and may lead to a lot of flickering, especially with TranslucentTB compatibility or dynamic/split mode enabled. ([#36](https://github.com/torchgm/RoundedTB/issues/36))
 - Rounded corners are not antialiased due to a Windows limitation (fixed in this fork with an overlay). ([#4](https://github.com/torchgm/RoundedTB/issues/4))
 - Dynamic mode won't hide the left side of the taskbar if the taskbar alignment has never been changed. This can be worked around by changing the alignment to Left and back to Center. ([#98](https://github.com/torchgm/RoundedTB/issues/98)) 
 - Dynamic mode/split mode only work correctly when the taskbar is horizontal at the top/bottom of the screen.
 - Split mode on Windows 10 only supports the main taskbar, secondary taskbars will not be split.
 - When using dynamic mode, the taskbar may occasionally become too large, too small or not update. This can usually be fixed by moving a window to or from that monitor or briefly changing the taskbar alignment. These issues will be reduced in upcoming updates, don't worry! I just need to refactor a lot of code first.
 - Compatibility with taskbar mods outside of TranslucentTB version 2021.5 is not currently guaranteed.

## Other info
RoundedTB is just a hobby of mine, and I'm certainly not an expert in this field, so I'm really sorry if you encounter a bug! If anything breaks catastrophically, press <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Esc</kbd> to open Task Manager, end RoundedTB and then restart Explorer. At worst, just reboot your PC. RoundedTB makes no permanent changes (though it will run on startup if you enable it from the tray icon), so restarting should clear any issues.

Feel free to let me know about any bugs by filing an issue so I can look into it. Alternatively if you want to discuss RoundedTB, get some insider sneak-peeks, need some assistance or just want to see what I'm up to, then feel free to join the [Discord server](https://discord.gg/wYQJd8VGSB).

### Configuring split mode on Windows 10
Split mode has a couple of limitations and requires a small amount of setup to get working properly.
#### Limitations
- Split mode doesn't resize itself automatically. This feature will be coming to RoundedTB for Windows 10 in the future.
- Toolbars are not compatible with split mode currently, and will need to be disabled apart from one. This is because toolbars are used to mark the "empty" space on the taskbar.
- Split mode only works when the taskbar is horizontal at the top or bottom of the screen, and on the primary monitor.
#### Setup
1. Right-click the taskbar and disable "Lock the taskbar".
2. Right-click it again and turn off any existing toolbars.
3. Right-click a third time, select Toolbars > Desktop.
4. Use the small <kbd>||</kbd> handle to resize the taskbar as you please.

Watch the following video for a guide on setting up split mode:

https://user-images.githubusercontent.com/31840547/134795022-1312d011-40f2-4641-8c8d-3d6c0e752747.mp4

