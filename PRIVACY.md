# Privacy policy

Twindro does not collect, store or send any personal data. It has no accounts, no analytics, no advertising and no telemetry.

## What stays on your computer

- Your phone's screen, sound, camera image and any recordings you make travel only between your phone and your computer, over USB or your own local network. They are never sent to the developer or to any third party.
- Your settings are saved in a file on your computer (`%APPDATA%\Twindro\state.json`).

## The only internet connection Twindro makes

The version downloaded from GitHub checks for a new version by asking the public GitHub API for the latest release of this repository:

- This happens when you press "Check for updates", and automatically at most once a day. You can turn the automatic check off on the About page.
- The request contains no personal data: only what any web request carries (your IP address, as seen by GitHub) and the app's name and version.
- If you choose to install an update, the installer is downloaded from GitHub.

GitHub handles these requests under its own [privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

The version installed from the Microsoft Store does not contact GitHub at all: it is updated by the Store.

## Third-party components

Twindro runs the bundled [scrcpy](https://github.com/Genymobile/scrcpy) and adb (Android Debug Bridge) tools to talk to your phone. They communicate only with the phone you connect.

## Contact

Questions about this policy: open an issue at <https://github.com/aessamm/twindro/issues>.

Last updated: 2 December 2026.
