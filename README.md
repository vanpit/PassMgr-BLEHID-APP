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

- Lokalny sejf KDBX 4 chroniony hasłem głównym; można eksportować zaszyfrowaną
  kopię. Nie ma mechanizmu odzyskiwania zapomnianego hasła.
- Dodawanie, wyszukiwanie i edycja wpisów, generator haseł oraz opcjonalne
  odblokowywanie biometryczne na obsługiwanych urządzeniach z Androidem 9+.
- Parowanie BLE z kodem wyświetlanym na donglu; po połączeniu porównaj jego
  identyfikator w aplikacji i na ekranie urządzenia. Aplikacja wybiera pierwszy
  znaleziony dongiel PassMgr — nie używaj jej w otoczeniu z wieloma
  niezweryfikowanymi urządzeniami.
- Wpisywanie loginu i hasła albo samego hasła. Protokół obsługuje wyłącznie
  drukowalne znaki ASCII, a komputer docelowy musi używać układu klawiatury US.
- Szuflada **Wyślij tekst** w aktualnej aplikacji pozwala wpisać dłuższy tekst i wykonać makra
  klawiaturowe `{{@SRT:...}}`, zależnie od możliwości dongla. Zobacz
  [instrukcję aplikacji](./PassMgr_app/README.md#wyślij-tekst) i
  [pełną specyfikację formatu](./PassMgr_app/shortcuts.md#polski).
- Automatyczna blokada sejfu po przejściu aplikacji w tło nie jest jeszcze
  zaimplementowana. Odinstalowanie aplikacji usuwa lokalny sejf; wcześniej
  wyeksportuj kopię i zachowaj hasło główne.

### Pobieranie i instalacja

W [wydaniu 0.1-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1-alpha)
znajduje się archiwum z firmware, APK oraz osobnymi instrukcjami wgrywania
firmware i instalowania aplikacji po polsku i angielsku. APK wymaga Androida
7.0+ oraz architektury **arm64-v8a**. Jest podpisany kluczem debugowym, nie
produkcyjnym: aktualizacja wymaga tego samego klucza. Zmiana podpisu może
wymagać odinstalowania aplikacji i wcześniejszego eksportu sejfu.

#### Instalacja firmware na T-Dongle-S3 (Windows)

Instrukcja dotyczy wyłącznie **LilyGo T-Dongle-S3 z pamięcią Flash 16 MB**.
Pełny obraz nadpisuje obszary pamięci urządzenia i może usunąć wcześniejsze
dane i parowania. Jeśli PassMgr jest już zainstalowany, użyj aktualizacji
opisanej poniżej zamiast ponownego wgrywania pełnego obrazu.

1. Pobierz `PassMgr-0.1-alpha.zip` z [wydania 0.1-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1-alpha)
   i rozpakuj archiwum. Zawiera ono plik `firmware-full.bin`.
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
`PassMgr-0.1.2-alpha.zip` z [wydania 0.1.2-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1.2-alpha).
Wykonaj kroki 2–5 powyżej, ale otwórz folder zawierający `firmware.bin`
i w kroku 4 użyj poniższego polecenia z właściwym numerem portu:

```powershell
py -m esptool --chip esp32s3 --port COM3 --baud 460800 write_flash 0x10000 firmware.bin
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
   & "C:\platform-tools\adb.exe" install -r .\PassMgr-0.1-alpha-arm64.apk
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

- A local KDBX 4 vault protected by a master password, with encrypted backup
  export. A forgotten master password cannot be recovered.
- Add, search and edit entries, generate passwords, and optionally unlock
  using biometrics on supported devices running Android 9+.
- BLE pairing uses a code displayed on the dongle. After connecting, compare
  its identifier in the app and on the device display. The app selects the
  first PassMgr dongle found; do not use it around multiple unverified devices.
- Type a username and password or just a password. The protocol supports
  printable ASCII only, and the target computer must use a US keyboard layout.
- The **Send text** drawer in the current app types longer text and executes `{{@SRT:...}}`
  keyboard macros, subject to dongle capabilities. See the
  [app instructions](./PassMgr_app/README.md#wyślij-tekst) (Polish) and the
  [full format specification](./PassMgr_app/shortcuts.md#english).
- Automatic vault locking when the app goes into the background is not yet
  implemented. Uninstalling the app deletes the local vault; export a backup
  and keep the master password first.

### Download and installation

[Release 0.1-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1-alpha)
contains one archive with the firmware, APK, and separate firmware flashing
and app installation instructions in Polish and English. The APK requires
Android 7.0+ and **arm64-v8a**. It is signed with a debug key, not a production
key: updates require the same key. Changing signatures may require
uninstalling the app, so export the vault first.

#### Install firmware on the T-Dongle-S3 (Windows)

These instructions are only for the **LilyGo T-Dongle-S3 with 16 MB flash**.
The full image overwrites areas of device memory and may remove existing data
and pairings. If PassMgr is already installed, use the update procedure below
instead of flashing the full image again.

1. Download `PassMgr-0.1-alpha.zip` from [release 0.1-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1-alpha)
   and extract it. It contains `firmware-full.bin`.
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
`PassMgr-0.1.2-alpha.zip` from [release 0.1.2-alpha](https://github.com/vanpit/PassMgr-BLEHID-APP/releases/tag/0.1.2-alpha).
Follow steps 2–5 above, but open the folder containing `firmware.bin` and
use the following command in step 4 with the correct port number:

```powershell
py -m esptool --chip esp32s3 --port COM3 --baud 460800 write_flash 0x10000 firmware.bin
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
   & "C:\platform-tools\adb.exe" install -r .\PassMgr-0.1-alpha-arm64.apk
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
