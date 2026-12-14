# Accessibility in scrcpy Seamless

Our goal is for you to set up a phone, start and stop mirroring, and change
settings using a keyboard. A control should have a clear name, show when it
has focus and explain what went wrong if an action fails.

## Using the Windows app

The portable app runs on Windows 11 x64 and Windows 10 x64 (build 19041 or
later). The [setup guide](README.md#connect-a-phone) covers Android requirements.

- Use **Tab** and **Shift+Tab** to move between controls in the main window.
- Press **Ctrl+F** in Settings to find an option without scrolling through the list.
- Open **Settings → Appearance** to change the theme and colors.

## Known limits

The mirror shows an image of the Android screen. A Windows screen reader
cannot read individual Android controls from that image. For spoken feedback
inside a phone app, use the accessibility tools on the phone.

We haven't verified every dialog and status message with a screen reader,
or every combination of monitor scaling and window size.

## Report a barrier

[Open an accessibility report](https://github.com/Nexusov/scrcpy-seamless/issues/new?template=accessibility.yml)
and tell us where you got stuck and what you expected to happen. A short
description is enough. Screenshots, recordings and medical information
are unnecessary. Reports are public.
