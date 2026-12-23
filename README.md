# PassMgr — BLE / USB HID

[Polski](#polski) | [English](#english)

## Polski

PassMgr to eksperymentalny menedżer haseł składający się z aplikacji Android
oraz firmware dla **LilyGo T-Dongle-S3**. Telefon łączy się z donglem przez
Bluetooth Low Energy (BLE), a dongiel działa na komputerze jako klawiatura
USB HID. Po potwierdzeniu w aplikacji może wpisać login i hasło w aktywnym
oknie komputera.

> **Uwaga:** to prototyp bez audytu bezpieczeństwa, nie gotowy produkt.
> Nie używaj prawdziwych haseł ani danych produkcyjnych podczas testów.

### Możliwości i ograniczenia

![WAŻNE — nowe parowanie BLE uruchamia przycisk BOOT na donglu. Naciśnij go, aby otworzyć 60-sekundowe okno parowania; kod pojawi się na ekranie urządzenia. Tryb nie uruchamia się automatycznie.](./assets/pairing-warning-pl.svg)

- **Sejf i wpisy:** KDBX 4 z hasłem głównym, eksport i przywracanie kopii,
  opcjonalna biometria od Androida 9 oraz domyślna ochrona przed zrzutami i
  nagrywaniem ekranu. Generator może zapamiętać długość i pulę znaków osobno
  dla każdego wpisu; po zapisaniu wygenerowanego hasła można użyć poprzedniego.
  Sejf nadal wymaga ręcznej blokady; wyeksportuj kopię
  przed odinstalowaniem aplikacji. Zapomnianego hasła głównego nie da się odzyskać.
- **Wpisywanie i szybkie akcje:** do pięciu przypiętych schematów na wpis,
  z kolejnością zmienianą przeciąganiem, oraz do pięciu konfigurowalnych szybkich
  akcji (klawisze, skróty, opóźnienia i tekst). Karty wpisów i szybkie akcje
  mają własne kolory. Login i hasło nadal wymagają drukowalnego ASCII i
  układu klawiatury US.
- **Szuflada Wyślij tekst:** import przez Androidowe **Udostępnij** lub
  schowek, biblioteka tekstów zapisywana w szyfrowanym sejfie, opcjonalny
  ENTER na końcu i zapamiętywany odstęp od 5 ms lub MAX (0 ms), jeśli dongiel go obsługuje. Polskie
  znaki wymagają obsługi prawego Alt i układu Polski programisty (lub
  zgodnego). Zobacz [instrukcję szuflady](./PassMgr_app/README.md#wyślij-tekst)
  oraz [format makr `{{@SRT:...}}`](./PassMgr_app/shortcuts.md#polski).
- **Wiele dongli:** jawne dodawanie i parowanie, własne nazwy, wybór ręczny
  lub automatyczny na podstawie siły sygnału oraz ponowne łączenie. Aplikacja
  używa jednego aktywnego dongla; gotowe połączenie może pozostać w tle do
  120 sekund, ale bez nowych transmisji. Po połączeniu porównaj identyfikator
  w aplikacji i na ekranie dongla.
- **Ustawienia dongla i diagnostyka:** wersje firmware, BLE i USB CDC, zmiana
  USB VID/PID, blokada nowych parowań lub zdalnego wejścia w bootloader,
  przegląd i usuwanie parowań, raport i konfigurowalne logowanie CDC. Zmiana
  VID/PID wymaga ponownego podłączenia USB.
- **Odbiór z komputera:** USB CDC 1.4 przesyła tekst UTF-8 do bufora
  odbiorczego w aplikacji przez BLE. ACK/NAK informuje o przyjęciu lub
  odrzuceniu ramki przez dongiel, nie o odebraniu jej przez telefon.
  Zobacz [opis kanału odbiorczego](./PassMgr_app/README.md#ręczny-kanał-odbiorczy-usb-cdc-14).
- **AI Shell:** integracja z LM Studio dla lokalnych sesji PowerShell i Bash,
  ze wskaźnikami pracy modelu i kontekstu, regulowanym czasem oczekiwania,
  zatrzymaniem i ponowieniem zapytania do modelu bez ponawiania polecenia.
  Sesja pozostaje przypisana do tego samego dongla, także po rozłączeniu.
  Zobacz [opis AI Shell](./PassMgr_app/README.md#ai-shell-i-lm-studio).
- **Nowy interfejs 0.8.8:** odświeżone karty, panele i komunikaty; w AI Shell
  osobne style dla poleceń, wyników, odpowiedzi modelu i komunikatów technicznych.

### Pobieranie i instalacja

[Wydanie 0.8.9](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.8.9)
zawiera APK 0.8.9 (kod 809), firmware 0.2.1 (BLE 1.0, EXT i USB CDC 1.4)
oraz instrukcje TXT po polsku i angielsku. APK wymaga Androida 7.0+
i architektury **arm64-v8a**. Do aktualizacji wymagany jest ten sam klucz
podpisu debugowego; przed ewentualną reinstalacją wyeksportuj sejf.

#### Instalacja firmware na T-Dongle-S3 (Windows)

Instrukcja dotyczy wyłącznie **LilyGo T-Dongle-S3 z pamięcią Flash 16 MB**.
Pełny obraz nadpisuje obszary pamięci urządzenia i może usunąć wcześniejsze
dane i parowania. Jeśli PassMgr jest już zainstalowany, użyj aktualizacji
opisanej poniżej zamiast ponownego wgrywania pełnego obrazu.

1. Pobierz `PassMgr-0.1-alpha.zip` z [wydania 0.1-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1-alpha)
   i rozpakuj archiwum. Zawiera ono plik `firmware-full.bin`. Po pierwszym wgraniu zaktualizuj firmware do wersji z paczki 0.8.9, jak opisano poniżej.
2. Zainstaluj [Python 3 dla Windows](https://www.python.org/downloads/windows/).
   Otwórz PowerShell i zainstaluj narzędzie do wgrywania:

   ```powershell
   py -m pip install esptool==4.9.0
   ```

3. Podłącz dongiel do USB. Otwórz **Menedżer urządzeń** Windows i w sekcji
   **Porty (COM i LPT)** znajdź jego numer, np. `COM3`. Jeśli port się nie
   pojawia albo wgrywanie nie może się połączyć, odłącz dongiel i podłącz go
   ponownie z wciśniętym przyciskiem **BOOT**, po czym zwolnij przycisk.
   Ponownie sprawdź numer portu.
4. Otwórz folder z rozpakowanym plikiem `firmware-full.bin`. W pasku adresu
   Eksploratora wpisz `powershell` i naciśnij Enter. Wpisz poniższe polecenie,
   zastępując `COM3` znalezionym numerem portu:

   ```powershell
   py -m esptool --chip esp32s3 --port COM3 --baud 460800 write_flash 0x0 firmware-full.bin
   ```

5. Po komunikacie o powodzeniu odłącz dongiel i podłącz go ponownie bez
   wciskania BOOT. Powinien uruchomić się ekran; numer portu może się zmienić.

**Aktualizacja istniejącej instalacji:** pobierz i rozpakuj
`PassMgr-0.8.9.zip` z [wydania 0.8.9](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.8.9).
Wykonaj kroki 2–5 powyżej, ale otwórz folder zawierający `PassMgr-fw.0.2.1-proto.1.0-ext.1.4-cdc.1.4.bin`
i w kroku 4 użyj poniższego polecenia z właściwym numerem portu:

```powershell
py -m esptool --chip esp32s3 --port COM3 --baud 460800 write_flash 0x10000 PassMgr-fw.0.2.1-proto.1.0-ext.1.4-cdc.1.4.bin
```

Aktualizacja nie nadpisuje NVS, gdzie zapisane są parowania BLE. Nie używaj
`erase_flash` ani nie nadpisuj NVS; pełny obraz nie służy do aktualizacji.

#### Instalacja APK przez USB (Windows)

1. Pobierz i rozpakuj [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools),
   np. do `C:\platform-tools`. Rozpakuj także archiwum wydania.
2. Na telefonie otwórz **Ustawienia > Informacje o telefonie** i naciśnij
   siedem razy **Numer kompilacji**, podając kod blokady, jeśli jest wymagany.
   Nazwy i położenie opcji mogą się różnić zależnie od producenta.
3. W ustawieniach otwórz **Opcje programisty** i włącz **Debugowanie USB**.
   Podłącz odblokowany telefon przez USB i zaakceptuj autoryzację debugowania.
4. W PowerShell, w katalogu rozpakowanego wydania, sprawdź połączenie
   i zainstaluj podpisany APK, dostosowując ścieżkę i nazwę pliku:

   ```powershell
   & "C:\platform-tools\adb.exe" devices
   & "C:\platform-tools\adb.exe" install -r .\PassMgr-0.8.9-arm64-signed.apk
   ```

   Telefon musi mieć status `device`, a nie `unauthorized` lub `offline`.
   Przy kilku urządzeniach dodaj `-s NUMER` przed `install`, używając numeru
   z `adb devices`. Po instalacji można wyłączyć debugowanie USB. Jeśli podpis
   nie pasuje, nie odinstalowuj aplikacji bez wcześniejszego eksportu sejfu.

### Struktura i budowanie

- [PassMgr_app](./PassMgr_app/) — aplikacja Avalonia/Android, współdzielony
  kod i testy. Do budowania Androida potrzebne są .NET 10 SDK z workloadem
  Android, Android SDK i JDK 21. Szczegóły: [README aplikacji](./PassMgr_app/README.md).
- [PassMgr_BLE_iface](./PassMgr_BLE_iface/) — firmware PlatformIO dla
  T-Dongle-S3. Szczegóły budowania i wgrywania:
  [README firmware](./PassMgr_BLE_iface/README.md). Ustaw właściwy port
  urządzenia zamiast lokalnie skonfigurowanego `COM13`.
- [Protokół BLE / USB HID](./PassMgr_BLE_iface/docs/protocol.md) opisuje
  parowanie, komunikaty i limity.

Obsługę KDBX zapewnia [pt.KeePassLibStd](https://github.com/panteam-net/pt.KeePassLibStd),
nieoficjalny port KeePassLib na licencji GPL-2.0-or-later.

## English

PassMgr is an experimental password manager consisting of an Android app and
firmware for the **LilyGo T-Dongle-S3**. The phone connects to the dongle over
Bluetooth Low Energy (BLE), while the dongle appears to the computer as a USB
HID keyboard. After confirmation in the app, it can type a username and
password into the computer's active window.

> **Warning:** this is an unaudited prototype, not a finished product.
> Do not use real passwords or production data during testing.

### Features and limitations

![IMPORTANT — BLE pairing is enabled with the BOOT button on the dongle. Press it to open a 60-second pairing window; the passkey appears on the device display. Pairing mode does not start automatically.](./assets/pairing-warning-en.svg)

- **Vault and entries:** master-password-protected KDBX 4, backup export and
  restore, optional biometrics on Android 9+, and screen capture and recording
  protection enabled by default. The password generator can remember length
  and character choices per entry. After saving a generated password, the
  previous password remains available. Vault locking remains manual; export a
  backup before uninstalling. A forgotten master password cannot be recovered.
- **Typing and quick actions:** pin up to five typing schemes per entry,
  reorder them by dragging, and configure up to five quick actions with keys,
  shortcuts, delays, and text. Entry cards and quick actions have their own
  colors. Usernames and passwords still require printable ASCII and a US
  keyboard layout.
- **Send text drawer:** import via Android **Share** or the clipboard, save
  reusable text in the encrypted vault, optionally press ENTER at the end,
  and remember a key interval as low as 5 ms or MAX (0 ms), when supported by the dongle. Polish
  characters require Right Alt support and the Polish (Programmers) layout
  or an equivalent. See the [drawer guide](./PassMgr_app/README.md#wyślij-tekst)
  (Polish) and the [`{{@SRT:...}}` macro format](./PassMgr_app/shortcuts.md#english).
- **Multiple dongles:** explicitly add and pair devices, name them, and
  select one manually or automatically by signal strength. The app uses one
  active dongle and reconnects when possible. A ready connection can survive
  in the background for up to 120 seconds without starting new transfers.
  Compare the dongle ID in the app and on the device display after connecting.
- **Dongle settings and diagnostics:** firmware, BLE and USB CDC versions,
  USB VID/PID, pairing and remote bootloader locks, bond listing and removal,
  a diagnostic report, and configurable CDC logging. Reconnect USB after
  changing VID/PID.
- **Receive text from the computer:** USB CDC 1.4 carries UTF-8 text via BLE
  to the app's receive buffer. ACK/NAK indicates whether the dongle accepted
  the frame, not whether the phone received it. See the
  [receive channel guide](./PassMgr_app/README.md#ręczny-kanał-odbiorczy-usb-cdc-14) (Polish).
- **AI Shell:** LM Studio integration for local PowerShell and Bash sessions,
  with model activity and context indicators, a configurable timeout, stop,
  and model-query retry without replaying the computer command. The session
  stays pinned to the same dongle across reconnects. See the
  [AI Shell guide](./PassMgr_app/README.md#ai-shell-i-lm-studio) (Polish).
- **Redesigned 0.8.8 interface:** refreshed cards, panels, and status messages,
  with separate AI Shell styles for commands, results, model replies, and
  technical messages.

### Download and installation

[Release 0.8.9](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.8.9)
includes APK 0.8.9 (code 809), firmware 0.2.1 (BLE 1.0, EXT and USB CDC 1.4),
and instructions in Polish and English. The APK requires Android 7.0+ and
**arm64-v8a**. Updates require the same debug signing key; export the vault
before reinstalling if the signature differs.

#### Install firmware on the T-Dongle-S3 (Windows)

These instructions are only for the **LilyGo T-Dongle-S3 with 16 MB flash**.
The full image overwrites areas of device memory and may remove existing data
and pairings. If PassMgr is already installed, use the update procedure below
instead of flashing the full image again.

1. Download `PassMgr-0.1-alpha.zip` from [release 0.1-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1-alpha)
   and extract it. It contains `firmware-full.bin`. After the initial flash, update to the firmware in the 0.8.9 archive as described below.
2. Install [Python 3 for Windows](https://www.python.org/downloads/windows/).
   Open PowerShell and install the flashing tool:

   ```powershell
   py -m pip install esptool==4.9.0
   ```

3. Plug the dongle into USB. Open Windows **Device Manager** and find its
   port under **Ports (COM & LPT)**, for example `COM3`. If no port appears
   or flashing cannot connect, unplug the dongle, hold **BOOT** while
   reconnecting it, then release the button. Check the port number again.
4. Open the folder containing the extracted `firmware-full.bin`. Type
   `powershell` in the Explorer address bar and press Enter. Run the command
   below, replacing `COM3` with the port number you found:

   ```powershell
   py -m esptool --chip esp32s3 --port COM3 --baud 460800 write_flash 0x0 firmware-full.bin
   ```

5. After the success message, unplug and reconnect the dongle without holding
   BOOT. Its display should start; the port number may change.

**Updating an existing installation:** download and extract
`PassMgr-0.8.9.zip` from [release 0.8.9](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.8.9).
Follow steps 2–5 above, but open the folder containing `PassMgr-fw.0.2.1-proto.1.0-ext.1.4-cdc.1.4.bin` and
use the following command in step 4 with the correct port number:

```powershell
py -m esptool --chip esp32s3 --port COM3 --baud 460800 write_flash 0x10000 PassMgr-fw.0.2.1-proto.1.0-ext.1.4-cdc.1.4.bin
```

The update does not overwrite NVS, where BLE pairings are stored. Do not use
`erase_flash` or overwrite NVS; the full image is not for updates.

#### Install the APK over USB (Windows)

1. Download and extract [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools),
   for example to `C:\platform-tools`. Extract the release archive as well.
2. On the phone, open **Settings > About phone** and tap **Build number**
   seven times, entering the screen lock if requested. Menu names and
   locations vary by manufacturer.
3. Open **Developer options** in Settings and enable **USB debugging**.
   Connect the unlocked phone by USB and accept the debugging authorization.
4. In PowerShell, from the extracted release directory, check the connection
   and install the signed APK, adjusting the path and filename:

   ```powershell
   & "C:\platform-tools\adb.exe" devices
   & "C:\platform-tools\adb.exe" install -r .\PassMgr-0.8.9-arm64-signed.apk
   ```

   The phone must appear as `device`, not `unauthorized` or `offline`. If
   several devices are listed, add `-s SERIAL` before `install`, using the
   serial from `adb devices`. USB debugging can be disabled afterwards. If
   the signature does not match, export the vault before uninstalling.

### Structure and building

- [PassMgr_app](./PassMgr_app/) — Avalonia/Android app, shared code and tests.
  Android builds require the .NET 10 SDK with the Android workload, Android SDK
  and JDK 21. See the [app README](./PassMgr_app/README.md) (in Polish).
- [PassMgr_BLE_iface](./PassMgr_BLE_iface/) — PlatformIO firmware for the
  T-Dongle-S3. See the [firmware README](./PassMgr_BLE_iface/README.md) for
  build and flashing details. Set the correct device port instead of the
  locally configured `COM13`.
- The [BLE / USB HID protocol](./PassMgr_BLE_iface/docs/protocol.md) documents
  pairing, messages and limits.

KDBX support uses [pt.KeePassLibStd](https://github.com/panteam-net/pt.KeePassLibStd),
an unofficial KeePassLib port licensed under GPL-2.0-or-later.
