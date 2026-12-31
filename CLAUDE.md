# ByteHop

ByteHop schickt Dateien im lokalen Netz zwischen PC (Windows, Linux) und Android-Handy hin und her,
ohne Cloud und ohne Kabel. Das iPhone kommt später. Gebaut mit C#, .NET 10 und Avalonia 12.

## Rahmen

- **Privates Projekt** für die eigene Familie, kein Projekt von GWeb. Die
  Arbeitsweise aus dem GWeb-Plugin gilt hier nicht: keine Tickets, keine Zeitbuchung, keine
  Team-Bereiche, kein Zurückführen in einen Hauptzweig.
- **Git-Repository, öffentlich auf GitHub.** Committen und pushen macht der Nutzer selbst; Claude committet nur
  auf seine Bitte und legt keine Branches oder Worktrees an.

## Sprache

- **Chat immer deutsch**, mit „Du“ – auch wenn Code, Kommentare, Logs oder Ausgaben englisch sind.
  Englisch nur, wenn der Nutzer selbst auf Englisch schreibt.
- **Code englisch**: Bezeichner, Kommentare, Testnamen, Ausgaben von Skripten. Einheitlich in der
  ganzen Codebasis.
- **Oberfläche deutsch und englisch**: Texte stehen deutsch im Code – `Loc.T("…")`, `Loc.F("… {0}", x)`,
  in Views `{l:T '…'}` – und englisch in `ByteHop/Localization/English.cs`, auch Benachrichtigungen auf
  Android. Neue oder geänderte Texte dort nachtragen; `python tools/check-translations.py` meldet fehlende
  Übersetzungen und deutschen Text ohne `Loc`.
- **Handbuch** in `docs/manual.de.md` und `docs/manual.en.md`: Ändert sich, was Nutzer sehen oder tun
  (Beschriftungen, Abläufe, Grenzen), beide Fassungen mitziehen; sie nennen die Beschriftungen wörtlich.
- **Release:** `CHANGELOG.md` (englisch) um die neue Version ergänzen. Kommt ein Paket hinzu, das mit ausgeliefert
  wird, gehört es in `THIRD-PARTY-NOTICES.md`.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `ByteHop.Core` | Alles ohne Oberfläche: Geräte, Verbindung, Suche im Netz, Übertragungen, Papierkorb, Protokoll, Einstellungen |
| `ByteHop.Core.Tests` | xUnit-Tests für den Kern |
| `ByteHop` | Gemeinsame Avalonia-Oberfläche (Views, ViewModels mit CommunityToolkit.Mvvm) |
| `ByteHop.Desktop` | Start für Windows und Linux |
| `ByteHop.Android` | Start für Android: `AndroidDevice`, Vordergrunddienst `ConnectionService` |
| `ByteHop.iOS`, `ByteHop.Browser` | Vorlagen, noch ohne eigene Arbeit |

Wichtige Stellen im Kern:

- `Devices/Device.cs` (abstrakt) → `DesktopDevice` (`WindowsDevice`, `LinuxDevice`) und
  `MobileDevice` (`AndroidDevice` im Android-Projekt). Ein Gerät ist Server und Client zugleich;
  `Device.Transfers.cs` holt, schickt und setzt abgebrochene Übertragungen fort; jede Datei
  bekommt erst nach passendem SHA-256 (`Files/FileHash.cs`) ihren Namen.
- `Connection/`: eigenes Kopplungsverfahren nach dem Vorbild von Bluetooth SSP (ECDH P-256,
  Zahlenvergleich), danach AES-GCM-Rahmen über TCP-Port 47813, Nachrichten als JSON. Jedes Gerät
  weist sich dabei mit seinem festen Geräteschlüssel aus (`DeviceKey`, gemerkt in `DeviceKeyPins`).
  Eine Sitzung beginnt erst, wenn das angefragte Gerät annimmt; warum, steht bei `IncomingRequest`.
- `Devices/Device.ServedTransfers.cs`: Übertragungen, die das andere Gerät hier ausführt – Fortschritt,
  Abschluss (beim Holen meldet ihn das holende Gerät mit `Complete` in `TransferEnd`) und Abbrechen von hier.
- `Devices/Device.Hidden.cs`: Was das andere Gerät nie sieht und erreicht – versteckte Einträge,
  halb empfangene Dateien und die eigenen Datenordner, auch in einer freigegebenen Home.
- Grenzen gegen Fluten: vor dem Koppeln Frames bis 64 KB und höchstens 16 offene Handshakes
  (`FrameStream.PairingFrameLength`, `ConnectionManager.MaxOpenHandshakes`); in der Sitzung höchstens
  16 gleichzeitige Antworten und 32 offene Übertragungen je Gerät (`Device.MaxOpenTransfers`). Dazu je Adresse
  höchstens 6 Anfragen pro Minute (`ConnectionManager.RequestsPerWindow`), eine einstellbare Zahl Geräte in der
  Suche (`DeviceSettings.MaxListedDevices`) und höchstens 1.000 Anfragen ohne Sitzung im Protokoll
  (`ActivityLog.MaxAttempts`); echte Sitzungen löscht nur der Nutzer.
- Bilder werden nur nach einem Blick in den Kopf dekodiert (`Files/ImageHeader.cs`): Vorschauen, die das andere
  Gerät schickt, nur als kleines PNG; eigene nur bis 50 Megapixel.
- Gleich aussehende Gerätenamen vergleicht `Naming/NameSkeleton.cs` (fremde Schriften, Striche, unsichtbare Zeichen).
- `Discovery/`: eigene mDNS-Suche, Diensttyp `_bytehop._tcp`.
- `Sessions/TransferJournal.cs`: offene Übertragungen für das Fortsetzen, 7 Tage.
- `Files/TrashStore.cs`: eigener Papierkorb, 30 Tage, nicht abschaltbar.
- `Activity/ActivityLog.cs`: Protokoll aller Sitzungen.

Änderungen am Protokoll (Nachrichten, Kopplung, Diensttyp) brauchen die neue Fassung auf allen Geräten – oder
eine Aushandlung wie bei den Dateistücken: Wer beim Koppeln `BinaryData` sendet, bekommt sie roh hinter dem JSON,
4 MB groß und vier gleichzeitig (`WireMessage.ToFrame`, `Device.PiecesFor`); ältere Fassungen weiter 1 MB im JSON.

## Daten der App

- Windows: Einstellungen, Protokoll, Journal in `%APPDATA%\ByteHop`, Papierkorb in
  `%LOCALAPPDATA%\ByteHop\Trash`. Linux: `~/.config/ByteHop` und `~/.local/share/ByteHop`.
- Gelöschtes von einem anderen Laufwerk liegt im versteckten Ordner `.ByteHop-Trash` oben auf diesem
  Laufwerk; die Freigaben zeigen ihn nie.
- Android: im privaten Speicher der App.

**Android-`ApplicationId` `io.github.eternaltestsystem.bytehop`:** nie wieder ändern. Eine neue ID wäre
eine zweite App; Einstellungen, Protokoll und Papierkorb blieben in der alten.

**Frühere Namen FileBridge und FileHop.** Absichtlich stehen geblieben, nicht „aufräumen“:

- Der Kern erkennt die alten Namen weiter: Datenordner `FileHop` oder `FileBridge` werden beim ersten
  Start umbenannt (`DesktopDevice.MoveFormerDataDirectories`), `.FileHop-Trash`, `.FileBridge-Trash`,
  `.filehop-part` und `.filebridge-part` werden gelesen und ausgeblendet. Belegt in
  `ByteHop.Core.Tests/Devices/FormerNameTests.cs`.

## Bauen und testen

```powershell
dotnet test --project ByteHop.Core.Tests\ByteHop.Core.Tests.csproj   # Tests des Kerns
dotnet run --project ByteHop.Desktop                                  # App auf dem PC starten
powershell -ExecutionPolicy Bypass -File .\publish.ps1 1.2.0         # Release 1.2.0 nach releases\ (dazu Testdateien Debug/Release ohne Installer), mit -Upload auch zu GitHub
```

- **Installer und Updates (Velopack, nur Windows und Linux):** `VelopackApp…Run()` steht als Erstes in
  `ByteHop.Desktop/Program.cs`; die UI kennt nur `IAppUpdater` aus `AppHost`. Jede
  Zielplattform ist ein eigener Kanal (`win-x64`, `linux-arm64`, …). Die Paket-ID ist `ByteHop.Desktop`,
  weil Velopack in einen Ordner dieses Namens installiert und `%LocalAppData%\ByteHop` den Papierkorb hält.
  Heruntergeladene Updates spielt Velopack nicht von selbst ein (`SetAutoApplyOnStartup(false)`), nur
  „Jetzt aktualisieren“ oder „Beim Start aktualisieren“. Linux auf ARM32 kann Velopack nicht: dort bleibt
  es bei einer einzelnen Datei ohne Updates.
- **Installer-Assistent und Install-Skript:** Unter Windows ersetzt `publish.ps1` Velopacks Ein-Klick-Setup
  durch einen Inno-Setup-Assistenten (`installer/windows/ByteHop.iss`), der Velopacks Setup still in den
  gewählten Ordner installieren lässt; den Compiler holt `installer/windows/InnoSetup.csproj` aus NuGet.
  Linux bekommt `ByteHop-<rid>.tar.gz` mit `installer/linux/install.sh` und `uninstall.sh`. Die
  Desktop-Verknüpfung legen nur diese an, nicht die App.
- **Updates auf Android:** `AndroidAppUpdater` lädt `ByteHop.apk` aus dem neuesten GitHub-Release
  (`ByteHop.Core/Updates/GitHubRelease.cs` prüft Version und Herkunft) und übergibt sie dem
  Android-Installer. Der Dateiname `ByteHop.apk` im Release darf sich deshalb nicht ändern.

- Tests, die nur unter einem anderen Betriebssystem oder nur mit privater Netzadresse laufen, werden
  übersprungen; unter Windows sind das drei.
- Android baut der Nutzer in Rider mit dem Android-Workload und spielt die APK aufs Handy. Ob eine Änderung
  auf dem Handy wirkt, prüft er dort; das lässt sich hier nicht belegen.
- Geändertes Verhalten im Kern bekommt einen Test. Hilfsmittel stehen in `TestSupport.cs`
  (`TestFolder.CreateFile` nimmt Pfade mit `/`).

## Fallstricke

- **Dialoge auf Android:** Solange die App im Hintergrund ist, wird kein Dialog geöffnet oder
  geschlossen; beim Zurückkehren baut `MainView` den Dialogbereich neu auf. Sonst blieb nach dem
  Antippen einer Benachrichtigung ein grauer Schleier ohne Dialog stehen. Begründung im Code bei
  `MainViewModel` (`_open`, `DialogHostReset`).
- **Vordergrunddienst auf Android:** Typ `connectedDevice`, nicht `dataSync`; `dataSync` ist ab
  Android 15 auf 6 Stunden am Tag begrenzt.
- **Pfade unter Windows:** Beide Trennzeichen kommen vor (`C:\Freigabe\Ordner/`). Pfade vor dem
  Vergleichen normalisieren, wie in `TrashStore.Move`.
