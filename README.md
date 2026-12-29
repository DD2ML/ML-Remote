# ML-Remote

Fernbedienung für Amateurfunkstationen im Browser. Ein Windows-PC an der Station verbindet die Radios, bedient wird im Browser am PC, Tablet oder Handy (Deutsch und Englisch).

**Radios:** FlexRadio 6000, Elecraft K3/K3S, Yaesu FT-2000 und FT-710, Icom IC-7300

**Funktionen:** Panadapter und Wasserfall, Audio und Mikrofon, CW, FT8/FT4, RTTY, RADE V2, Rotoren, Antenna Genius, Power Genius XL, DX-Cluster, Log mit Wavelog, mehrere Benutzer und Radios gleichzeitig

**ML-Remote Link** (Ordner `link`) ist ein kleines Windows-Programm für den PC mit dem Logprogramm: CAT, PTT, WinKeyer und UDP-Logging über ML-Remote. Ab 1.2.0 zeigt es ein Radio der Station als FlexRadio im eigenen Netz an, für Maestro und AetherSDR.

## Installation

Installer unter [Releases](https://github.com/DD2ML/ML-Remote/releases) laden und starten. Sie sind nicht signiert, Windows zeigt deshalb eine Warnung. Anleitung: [LIESMICH.md](LIESMICH.md), für Link [link/LIESMICH.txt](link/LIESMICH.txt).

Verantwortlich für die Aussendung ist der Funkamateur, der die Station betreibt.

## Aufbau

| Ordner | Inhalt |
|---|---|
| `src` | Gateway (Node.js 22) |
| `public` | Oberfläche im Browser |
| `native` | Hilfsprogramme für FT8/FT4, RADE und FT-710 (C/C++) |
| `build` | Tray-Programm und Installer |
| `link` | ML-Remote Link (C#) |

## Selbst bauen

Unter Linux mit Node.js 22, mingw-w64, Mono (`mcs`) und NSIS:

1. Hilfsprogramme: `native/ftx/build.sh`, `native/ft710/build.sh` und `native/rade/build.sh`. Für RADE vorher [rade_c](https://github.com/freedv/rade_c) v2.0.0 für Linux und Windows bauen und die Pfade in `RADE`, `RL` und `RW` angeben.
2. `NODE_EXE=/pfad/zu/node.exe build/build.sh` erzeugt beide Installer.

## Lizenz

GPLv3, siehe [LICENSE](LICENSE). Verwendete Komponenten: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

73, DD2ML
