# Shortcuts

Actions can be performed on the scrcpy window using keyboard and mouse
shortcuts.

The examples use left <kbd>ALT</kbd>. Left <kbd>Super</kbd> also works by default.

On Windows, use the × button to hide Mirror tools. Press <kbd>ALT</kbd>+<kbd>F8</kbd>
in the mirror window to show the panel again.

Use `--shortcut-mod` to change the modifier. Possible keys are `lctrl`, `rctrl`,
`lalt`, `ralt`, `lsuper` and `rsuper`. For example:

```bash
# use RCtrl for shortcuts
scrcpy --shortcut-mod=rctrl

# use either LCtrl or LSuper for shortcuts
scrcpy --shortcut-mod=lctrl,lsuper
```

_<kbd>[Super]</kbd> is typically the <kbd>Windows</kbd> or <kbd>Cmd</kbd> key._

[Super]: https://en.wikipedia.org/wiki/Super_key_(keyboard_button)

 | Action                                      |   Shortcut
 | ------------------------------------------- |:-----------------------------
 | Quit                                        | <kbd>ALT</kbd>+<kbd>q</kbd>
 | Switch fullscreen mode                      | <kbd>ALT</kbd>+<kbd>f</kbd> \| <kbd>F11</kbd>
 | Rotate display left                         | <kbd>ALT</kbd>+<kbd>←</kbd> _(left)_
 | Rotate display right                        | <kbd>ALT</kbd>+<kbd>→</kbd> _(right)_
 | Flip display horizontally                   | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>←</kbd> _(left)_ \| <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>→</kbd> _(right)_
 | Flip display vertically                     | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>↑</kbd> _(up)_ \| <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>↓</kbd> _(down)_
 | Pause or re-pause display                   | <kbd>ALT</kbd>+<kbd>z</kbd>
 | Unpause display                             | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>z</kbd>
 | Reset video capture/encoding                | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>r</kbd>
 | Resize window to 1:1 (pixel-perfect)        | <kbd>ALT</kbd>+<kbd>g</kbd>
 | Resize window to remove black borders       | <kbd>ALT</kbd>+<kbd>w</kbd> \| _Double-left-click¹_
 | Click on `HOME`                             | <kbd>ALT</kbd>+<kbd>h</kbd> \| _Middle-click_
 | Click on `BACK`                             | <kbd>ALT</kbd>+<kbd>b</kbd> \| <kbd>ALT</kbd>+<kbd>Backspace</kbd> \| _Right-click²_
 | Click on `APP_SWITCH`                       | <kbd>ALT</kbd>+<kbd>s</kbd> \| _4th-click³_
 | Click on `MENU` (unlock screen)⁴            | <kbd>ALT</kbd>+<kbd>m</kbd>
 | Click on `VOLUME_UP`                        | <kbd>ALT</kbd>+<kbd>↑</kbd> _(up)_
 | Click on `VOLUME_DOWN`                      | <kbd>ALT</kbd>+<kbd>↓</kbd> _(down)_
 | Click on `POWER`                            | <kbd>ALT</kbd>+<kbd>p</kbd>
 | Power on                                    | _Right-click²_
 | Turn device screen off (keep mirroring)     | <kbd>ALT</kbd>+<kbd>o</kbd>
 | Turn device screen on                       | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>o</kbd>
 | Rotate device screen                        | <kbd>ALT</kbd>+<kbd>r</kbd>
 | Expand notification panel                   | <kbd>ALT</kbd>+<kbd>n</kbd> \| _5th-click³_
 | Expand settings panel                       | <kbd>ALT</kbd>+<kbd>n</kbd>+<kbd>n</kbd> \| _Double-5th-click³_
 | Collapse panels                             | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>n</kbd>
 | Copy to clipboard⁵                          | <kbd>ALT</kbd>+<kbd>c</kbd>
 | Cut to clipboard⁵                           | <kbd>ALT</kbd>+<kbd>x</kbd>
 | Synchronize clipboards and paste⁵           | <kbd>ALT</kbd>+<kbd>v</kbd>
 | Inject computer clipboard text              | <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>v</kbd>
 | Open keyboard settings (HID keyboard only)  | <kbd>ALT</kbd>+<kbd>k</kbd>
 | Enable/disable FPS counter (on stdout)      | <kbd>ALT</kbd>+<kbd>i</kbd>
 | Pinch-to-zoom/rotate                        | <kbd>Ctrl</kbd>+_click-and-move_
 | Tilt vertically (slide with 2 fingers)      | <kbd>Shift</kbd>+_click-and-move_
 | Tilt horizontally (slide with 2 fingers)    | <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+_click-and-move_
 | Drag & drop APK file                        | Install APK from computer
 | Drag & drop non-APK file                    | [Push file to device](control.md#push-file-to-device)
 | Turn on the camera torch (camera mode only) | <kbd>ALT</kbd>+<kbd>t</kbd>
 | Turn off the camera torch (camera mode only)| <kbd>ALT</kbd>+<kbd>Shift</kbd>+<kbd>t</kbd>
 | Zoom camera in (camera mode only)           | <kbd>ALT</kbd>+<kbd>↑</kbd> _(up)_
 | Zoom camera out (camera mode only)          | <kbd>ALT</kbd>+<kbd>↓</kbd> _(down)_

_¹Double-click on black borders to remove them._  
_²Right-click turns the screen on if it was off, presses BACK otherwise._  
_³4th and 5th mouse buttons, if your mouse has them._  
_⁴For react-native apps in development, `MENU` triggers development menu._  
_⁵Only on Android >= 7._

Shortcuts with repeated keys are executed by releasing and pressing the key a
second time. For example, to execute "Expand settings panel":

 1. Press and keep pressing <kbd>ALT</kbd>.
 2. Then double-press <kbd>n</kbd>.
 3. Finally, release <kbd>ALT</kbd>.

All <kbd>Ctrl</kbd>+_key_ shortcuts are forwarded to the device, so they are
handled by the active application.
