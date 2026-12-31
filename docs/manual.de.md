# ByteHop – Handbuch

Mit ByteHop schickst Du Dateien zwischen PC und Handy durchs eigene WLAN: verschlüsselt, ohne Cloud und
ohne Kabel. Dieses Handbuch zeigt die Aufgaben der Reihe nach, vom ersten Start bis zum Papierkorb.

[English version](manual.en.md)

## Inhalt

1. [Installieren](#installieren)
2. [Verbinden](#verbinden)
3. [Ordner freigeben](#ordner-freigeben)
4. [Herunterladen und hochladen](#herunterladen-und-hochladen)
5. [Löschen und Löschmodus](#löschen-und-löschmodus)
6. [Papierkorb](#papierkorb)
7. [Protokoll](#protokoll)
8. [Einstellungen](#einstellungen)
9. [Updates](#updates)
10. [Häufige Fragen](#häufige-fragen)

## Installieren

Die Dateien liegen bei jeder Version auf der [Release-Seite](https://github.com/eternaltestsystem/ByteHop/releases).

- **Windows:** `…-win-x64-Setup.exe` starten (auf älteren PCs `win-x86`, auf ARM-Geräten `win-arm64`).
  Der Assistent fragt nach Sprache und Ordner; am Ende wählst Du, ob ByteHop gleich startet und ob eine
  Verknüpfung auf den Desktop kommt. ByteHop steht danach im Startmenü. Fragt die Firewall beim ersten
  Start, erlaube **Private Netzwerke**. Deinstallieren: Windows-Einstellungen › **Apps**.
- **Linux:** `ByteHop-linux-x64.tar.gz` (auf ARM-Geräten `linux-arm64`) herunterladen, entpacken und im
  Ordner `sh install.sh` ausführen. Das Skript fragt nach Sprache, Ordner, Desktop-Verknüpfung und Start
  und trägt ByteHop ins Anwendungsmenü ein. Deinstallieren: `sh uninstall.sh` im gewählten Ordner. Für
  32-Bit-ARM gibt es `ByteHop-linux-arm`: ausführbar machen (`chmod +x`) und starten.
- **Android (ab Version 7):** `ByteHop.apk` öffnen und die Installation erlauben. Beim ersten Start fragt
  ByteHop nach dem **Zugriff auf alle Dateien**; ohne ihn kann es keine Ordner zeigen und nichts ablegen.

## Verbinden

Beide Geräte müssen im selben Netz sein und ByteHop geöffnet haben.

1. Auf der Seite **Geräte** erscheinen die anderen Geräte von selbst, meist nach Sekundenbruchteilen.
2. Tippe neben dem Gerät auf **Verbinden** und wähle, wer die Freigaben sieht:
   - **Nur ich sehe die Freigaben:** Du siehst die Ordner des anderen Geräts, es sieht Deine nicht.
   - **Wir sehen uns gegenseitig:** Beide sehen die Freigaben des anderen.
3. Das andere Gerät zeigt einen **sechsstelligen Code**. Gib ihn bei Dir ein.
4. Auf dem anderen Gerät **Annehmen** tippen. Ab jetzt ist die Verbindung verschlüsselt.

Taucht ein Gerät nicht auf, etwa in einem Hotspot, tippe auf **IP-Adresse eingeben** und gib die Adresse
des anderen Geräts ein (sieht etwa so aus: `192.168.178.23`).

**Warnzeichen:** Ein gelbes Dreieck heißt, dass etwas nicht zum bekannten Gerät passt: Ein anderes Gerät
nutzt denselben oder einen sehr ähnlichen Namen, es weist sich mit einem anderen Schlüssel aus als beim
letzten Mal, oder unter der Adresse hat ein anderes Gerät geantwortet. Verbinde Dich dann nur, wenn Du
sicher weißt, welches Gerät es ist, zum Beispiel weil es neu eingerichtet wurde. **Nicht mehr warnen**
blendet die Warnung für dieses Gerät aus.

Wer sich mehr als sechsmal in einer Minute verbinden will oder dreimal einen falschen Code eingibt, muss
kurz warten.

Mit **Trennen** beendest Du die Verbindung; das geht auf beiden Geräten.

## Ordner freigeben

Andere Geräte sehen nur Ordner, die Du freigibst.

1. Öffne die Seite **Freigaben** und tippe auf **Ordner freigeben …**.
2. Wähle den Ordner. Mit **Entfernen** nimmst Du eine Freigabe zurück.

Versteckte Dateien und Ordner (etwa `.ssh` oder `AppData`), halb empfangene Dateien und die Daten von
ByteHop selbst sieht ein anderes Gerät nie, auch nicht in einem freigegebenen Ordner. Systemordner lassen
sich nur herunterladen, dort kann niemand etwas ablegen oder löschen.

## Herunterladen und hochladen

Auf der Seite **Dateien** steht links Dein Gerät, rechts das andere.

- **Herunterladen:** Rechts Dateien oder Ordner auswählen, links den Zielordner öffnen und
  **← Herunterladen** tippen.
- **Hochladen:** Links auswählen, rechts den Zielordner öffnen und **Hochladen →** tippen. Das andere
  Gerät muss **Hochladen erlauben** eingeschaltet haben.

Ohne **Automatischen Modus** fragt das andere Gerät bei jeder Übertragung nach („… möchte Dateien
herunterladen“). Gibt es eine Datei schon, wählst Du **Überschreiben**, **Beide behalten** oder
**Überspringen**; eine Antwort kann für alle Dateien im Ordner gelten.

Während der Übertragung zeigen **beide** Geräte Fortschritt und Geschwindigkeit, und beide können
abbrechen. Das Gerät, bei dem angefragt wurde, meldet sich mit einer Benachrichtigung, sobald alle Dateien
übertragen sind. Jede Datei wird nach der Übertragung mit SHA-256 geprüft.

**Abgebrochen?** Bricht eine Übertragung ab, etwa weil das WLAN weg war, bietet ByteHop beim nächsten
Verbinden **Fortsetzen** oder **Verwerfen** an. Fortgesetzt wird an der Stelle, an der es aufgehört hat.

**Vorschaubilder:** Auf dem PC zeigt die Dateiliste kleine Vorschaubilder von Fotos (JPEG, PNG, GIF, BMP
und WebP); abschalten kannst Du das in den Einstellungen.

## Löschen und Löschmodus

Auf einem anderen Gerät löschen geht nur im **Löschmodus**, damit nicht aus Versehen etwas verschwindet.

1. Das andere Gerät muss **Löschen erlauben** eingeschaltet haben.
2. Tippe auf der Seite **Dateien** auf **Löschmodus einschalten …**. Ohne automatischen Modus muss das
   andere Gerät zustimmen.
3. Für die eingestellte Zeit (Standard: 5 Minuten) kannst Du dort löschen. **Löschmodus beenden** schaltet
   ihn vorher aus.

Gelöschte Dateien landen 30 Tage im Papierkorb des Geräts, dem sie gehören. Auch eine überschriebene Datei
kommt dorthin.

## Papierkorb

Die Seite **Papierkorb** (auf dem Handy unter **Einstellungen**) zeigt alles, was auf diesem Gerät gelöscht
oder überschrieben wurde, mit dem Gerät, das es gelöscht hat.

- **Zurückholen** legt die Datei wieder an ihren alten Platz. Liegt dort inzwischen eine andere, kannst Du sie
  unter neuem Namen zurückholen.
- **Endgültig löschen** entfernt sie sofort, **Papierkorb leeren** alles.
- Nach 30 Tagen löscht ByteHop von selbst; daneben steht, wann.

Der Papierkorb lässt sich nicht abschalten.

## Protokoll

Die Seite **Protokoll** zeigt jede Verbindung mit allem, was dabei geschah: Herunterladen, Hochladen,
Löschen, auch abgelehnte Anfragen.

- Links wählst Du eine Sitzung, darüber filterst Du nach Aktion, Ergebnis, Zeitraum, Gerät oder Dateiname.
- **Tippe auf einen Eintrag**, um alle Angaben zu sehen: vollständiger Dateiname, Größe, wer die Aktion
  gestartet hat, Ergebnis und Grund, dazu das Gerät mit Rechner, System und Gerätekennung.
- **Sitzung löschen** entfernt eine Sitzung, **Protokoll leeren** alles.

Echte Sitzungen löscht ByteHop nie von selbst. Von Anfragen, aus denen keine Verbindung wurde, bleiben die
neuesten 1.000.

## Einstellungen

**Was andere bei diesem Gerät dürfen:**

| Einstellung | Bedeutung |
|---|---|
| Hochladen erlauben | Andere dürfen Dateien bei diesem Gerät ablegen. |
| Löschen erlauben | Andere dürfen im Löschmodus Dateien löschen. |
| Automatischer Modus | Andere dürfen ohne Nachfrage herunterladen, hochladen und löschen. Nur einschalten, wenn Du allen Geräten im Netz vertraust. |
| Löschmodus Dauer | Wie lange ein Löschmodus gilt (1 bis 60 Minuten). |

Herunterladen aus Deinen Freigaben ist immer erlaubt, solange Du eine Verbindung angenommen hast.

**Dieses Gerät:**

| Einstellung | Bedeutung |
|---|---|
| Anzeigename | So sehen andere Dein Gerät. Leer lässt den zufälligen Namen. |
| Sprache | Deutsch oder Englisch. |
| Anzahl Geräte in der Liste | Wie viele Geräte die Seite „Geräte“ höchstens zeigt (20 bis 1.000, Standard 250). |
| Vorschaubilder in der Dateiliste | Nur am PC. |

## Updates

ByteHop aktualisiert sich über die Release-Seite, am PC wie auf dem Handy:

- Die Seite **Updates** (am Handy: **Einstellungen** › **Updates**) zeigt die installierte Version.
  **Nach Updates suchen** zeigt, ob es eine neue gibt, lädt sie aber noch nicht.
- **Jetzt aktualisieren** lädt sie und trennt eine laufende Verbindung. Am PC installiert ByteHop dann und
  startet neu. Auf dem Handy fragt Android, ob Du die neue Version installieren willst; beim ersten Mal
  musst Du ByteHop erlauben, Apps zu installieren, und danach noch einmal tippen.
- **Beim Start aktualisieren** (nur am PC, Standard: aus) macht das bei jedem Start von selbst.

Die Datei für Linux ARM32 aktualisierst Du von Hand. Deine Einstellungen bleiben immer erhalten.

## Häufige Fragen

**Das andere Gerät erscheint nicht.**
Beide müssen im selben WLAN sein und ByteHop geöffnet haben. Manche Router trennen Geräte voneinander
(„Gastnetz“, „Client-Isolation“); dann hilft nur ein anderes Netz. Unter Windows muss die Firewall
ByteHop für **Private Netzwerke** erlauben. Notfalls verbindest Du Dich über **IP-Adresse eingeben**.

**Funktioniert ByteHop über ein VPN, etwa im Firmennetz?**
Teilweise. Von selbst erscheinen die Geräte dort meist nicht, weil VPNs die Suche im Netz (Multicast) nicht
weiterleiten. Über **IP-Adresse eingeben** klappt es, wenn
- das VPN private Adressen vergibt (10.x.x.x, 172.16.x.x bis 172.31.x.x oder 192.168.x.x),
- es Verbindungen von Gerät zu Gerät erlaubt (viele Firmen-VPNs sperren das; dann hilft nur die IT) und
- die Firewall den TCP-Port 47813 durchlässt. Unter Windows zählt ein Firmen-VPN oft als Domänennetzwerk,
  nicht als privates Netzwerk.

VPNs mit Adressen aus 100.64.0.0/10, etwa Tailscale, werden nicht unterstützt: Diesen Bereich nutzen auch
Mobilfunkanbieter, deshalb nimmt ByteHop dort keine Verbindungen an.

**Was heißt das gelbe Dreieck?**
Siehe [Warnzeichen](#verbinden). Im Zweifel nicht verbinden.

**Kann jemand im selben WLAN meine Dateien sehen?**
Nein. Ohne Deinen Code und Dein **Annehmen** entsteht keine Verbindung, und auch dann sieht das andere
Gerät nur Deine Freigaben. Alles ist verschlüsselt.

**Wie schnell ist ByteHop?**
So schnell wie Netz und Speicher erlauben: im Gigabit-Kabelnetz etwa 110 MB/s, mit 2,5 GBit/s mehr, im
WLAN typisch 5 bis 100 MB/s. Viele sehr kleine Dateien gehen langsamer als eine große, weil jede Datei einzeln angefragt wird.

**Wohin kommen heruntergeladene Dateien?**
In den Ordner, den Du links geöffnet hast. Auf dem Handy brauchst Du dafür den Zugriff auf alle Dateien.

**Die Übertragung ist abgebrochen.**
Verbinde Dich erneut; ByteHop bietet **Fortsetzen** an. Halb empfangene Dateien bleiben 7 Tage dafür liegen.

**Ich habe aus Versehen etwas gelöscht.**
Auf dem Gerät, dem die Datei gehört, im **Papierkorb** auf **Zurückholen** tippen.
