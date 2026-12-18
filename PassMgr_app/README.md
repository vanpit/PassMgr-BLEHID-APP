# PassMgr — aplikacja startowa

Prototyp Android / Avalonia dla protokołu BLE v1 z `..\PassMgr_BLE_iface\docs\protocol.md`.
Aplikacja skanuje wyłącznie na pierwszym planie, utrzymuje jedno aktywne
połączenie GATT i ponawia połączenie z zapamiętanym donglem po rozłączeniu.
Pozostałe zapamiętane dongle monitoruje przez reklamy BLE z UUID usługi PassMgr;
automatyczny wybór korzysta z uśrednionego RSSI i histerezy. Android 12+
wymaga uprawnień do wyszukiwania i łączenia urządzeń w pobliżu, starsze wersje
również uprawnienia lokalizacji (oraz włączonej lokalizacji). Bluetooth musi być
włączony. Koło zębate w karcie dongla otwiera menedżer: skanowanie, jawne
dodawanie/parowanie, nazwy, wybór ręczny i usuwanie. Nowe urządzenie jest
parowane dopiero po jego wybraniu; wymagany jest fizyczny tryb parowania dongla
i potwierdzenie systemowego dialogu Androida. Kompatybilność potwierdza
identyfikator `deviceId` z protokołu, a nie nazwa reklamowa. Po aktualizacji
pojedyncze, wcześniej sparowane urządzenie jest migrowane automatycznie, jeśli
jest jedynym wykrytym kompatybilnym urządzeniem systemowym.
Menedżer pokazuje etapy dodawania; systemowe sparowanie Bluetooth jest
oddzielone od uwierzytelnienia i negocjacji GATT. Urządzenie już sparowane nie
jest parowane ponownie. Podczas ręcznego dodawania automatyczne przełączanie
zostaje wstrzymane; przejściowe błędy transportu GATT ponawiają połączenie bez
kończenia operacji jako błąd, natomiast niezgodny `deviceId` kończy ją od razu.

Lista i tryb wyboru są przechowywane lokalnie w preferencjach aplikacji;
klucze parowania pozostają w Androidzie, a ustawienie `allowBackup=false`
wyklucza je z backupów aplikacji. Usunięcie dongla w aplikacji nie usuwa
systemowego powiązania Bluetooth — w razie potrzeby usuń je ręcznie w
ustawieniach Bluetooth Androida.

Górny pasek udostępnia eksport bazy (strzałka w górę), przywracanie backupu
(strzałka w dół) i blokowanie sejfu (kłódka) jako przyciski ikonowe.
Przyciski mają opisy dostępności i podpowiedzi.

Aplikacja używa ciemnego motywu **Midnight Blue & Electric Teal**:
granatowe powierzchnie, turkusowe akcje główne i zaznaczenia, niebieskie
akcje dodatkowe oraz różowe błędy i usuwanie. Paleta jest zdefiniowana
centralnie w `PassMgr/Themes/Midnight.axaml`, a mapowanie stanów kontrolek
Fluent2 w `PassMgr/Themes/Fluent2MidnightResources.axaml`.

Przy pierwszym uruchomieniu utwórz sejf, podając i powtarzając hasło główne
(minimum 8 znaków; zalecane jest długie, unikalne hasło). Nie ma mechanizmu
odzyskiwania hasła głównego. Dodaj wpis przez **+**: nazwę, login i hasło
albo wygeneruj hasło 20-znakowe. Wyszukiwarka filtruje nazwę i login.
Rozwiń kartę, aby usunąć wpis lub wybrać jeden z dwóch sposobów wpisywania:
login, TAB, hasło, ENTER albo samo hasło, bez dodatkowych klawiszy.
Przez **Edytuj wpis** można zmienić nazwę, login lub hasło. Opcja **Zmień
hasło** generuje nowe hasło; po zapisaniu wpisu hasło sprzed tej operacji
pozostaje w szyfrowanej bazie jako pole `PassMgr.PreviousPassword`. Kolejne
generowanie i zapis zastępują je poprzednim aktualnym hasłem. Ręczna edycja
hasła nie zmienia tego zapisanego pola: przycisk **Stare hasło** wysyła hasło
sprzed ostatniej zapisanej zmiany przez generator, bez TAB ani ENTER.
Pod panelem dongla dostępnych jest do pięciu szybkich akcji. Naciśnij **+**,
aby utworzyć sekwencję kroków KEY, SHORTCUT, DELAY lub TEXT. Przytrzymaj
przycisk akcji, aby ją edytować albo usunąć. Edytor zmniejsza dostępną
wysokość zgodnie z obszarem klawiatury ekranowej Androida; stopka pozostaje
nad klawiaturą, a lista kroków jest niezależnie przewijalna.
Wykonanie wymaga połączenia z
donglem; aplikacja sprawdza jego zgłoszone możliwości przed wysłaniem całej
sekwencji. Dla rozszerzenia 1.2 pobiera również `macroCapabilities`, nawet
jeżeli operacja nie figuruje w `info.operations`; bazowe `protocolVersion`
pozostaje wtedy równe `1.0`. Wyniki operacji są wyświetlane we wspólnym
obszarze pod listą loginów: sukcesy na turkusowo, informacje na niebiesko,
ostrzeżenia na bursztynowo, błędy na czerwono. Sukces znika po 3 sekundach;
błąd pozostaje do następnej operacji. Nowy komunikat zastępuje poprzedni.
Diagnostyka BLE zawiera timestampy, stany bondingu, kody/statusy GATT oraz
metadane żądań i odpowiedzi. Nie zapisuje adresów Bluetooth, kodów PIN,
kluczy parowania, treści tekstów, haseł ani pełnych poleceń.
Teksty szybkich akcji są przechowywane jako chronione pola w tej
samej bazie KeePass. Protokół 1.2 obsługuje wiele niezależnych kroków TEXT;
rozszerzenie 1.1 może wykonać najwyżej jeden tekst jako `customtext`, a
urządzenie bez rozszerzenia 1.1 nie obsługuje tekstu ani opóźnień w makrze.
Zmiana w aplikacji nie zmienia hasła w serwisie: ustaw nowe hasło również tam.
Przed potwierdzeniem ustaw fokus w docelowym oknie komputera. Nie zmieniaj
fokusu aż do komunikatu o zakończeniu.

Uchwyt u dołu ekranu otwiera szufladę wysyłania tekstu; przy otwarciu
aplikacja pobiera tekst ze schowka. Pole zachowuje spacje i wcięcia, a CR,
LF oraz CRLF wysyłane są jako ENTER, a tabulatory jako TAB, bez zamiany
na spacje. Obsługiwane są drukowalne znaki ASCII i układ klawiatury US;
pozostałe znaki są zgłaszane przed wysłaniem.
Suwak oferuje 5–50 ms co 5 ms (domyślnie 10 ms), również wewnątrz tekstu.
Firmware nie obsługuje 5 ms: minimalna wartość wynosi 10 ms i wysyłanie przy
wyborze 5 ms jest zablokowane. Wartość suwaka nie jest zapisywana; wraca do
10 ms po wklejeniu nowej treści lub wyczyszczeniu pola. Poprzednie ustawienie dongla jest przywracane po
operacji, także przy ponownym połączeniu po rozłączeniu w jej trakcie.
Tekst dzielony jest na potwierdzane fragmenty do 20 naciśnięć, dodatkowo
ograniczone możliwościami dongla i rozmiarem BLE; granice fragmentów nie
dodają ENTER. Stop wysyła żądanie anulowania, jeśli dongiel je obsługuje;
w przeciwnym razie bieżący fragment może potrwać do około 1 s przy 50 ms
na klawisz albo do 5 s dla osobnej akcji DELAY, plus opóźnienia komunikacji.
Postęp obejmuje tylko fragmenty potwierdzone jako zakończone. Po zatrzymaniu lub błędzie część bieżącego
fragmentu może być już wpisana — sprawdź komputer przed ponowieniem.
Treść nie jest zapisywana w ustawieniach ani logach aplikacji.

Przycisk `{ }` włącza lub wyłącza interpretację sekwencji klawiszowych;
przy każdym otwarciu szuflady jest ona domyślnie włączona. Rozpoznawane są wyłącznie
znaczniki z prefiksem `@SRT:`, np. `{{@SRT:ENTER}}`,
`{{@SRT:CTRL+SHIFT+ESC}}`, `{{@SRT:WIN+R}}` i `{{@SRT:DELAY:1000}}`.
Pozostałe klamry i backslashe są zwykłym tekstem; nazwy nie rozróżniają
wielkości liter. DELAY wynosi od 1 do 5000 ms, niezależnie od suwaka.
Pomoc w szufladzie pokazuje klawisze i modyfikatory zgłoszone przez
połączony dongiel. Po naciśnięciu Wyślij aplikacja sprawdza cały tekst
i możliwości dongla, a następnie natychmiast wykonuje akcje. Ustaw wcześniej
fokus w docelowym oknie komputera. Skróty z modyfikatorami wymagają
rozszerzenia protokołu 1.2.
Po połączeniu porównaj identyfikator dongla w aplikacji z jego wyświetlaczem.
W razie rozłączenia lub przekroczenia czasu wynik może być nieznany — sprawdź
komputer przed ponowną próbą. Tekst jest ograniczony do drukowalnego ASCII i
komputer musi używać układu klawiatury US. Login i hasło muszą mieścić się
w limitach protokołu, w tym łącznym limicie długości polecenia BLE.

Sejf jest lokalnym plikiem KDBX 4 (ChaCha20, AES-KDF, 600 000 rund)
zabezpieczonym hasłem głównym. Zapis odbywa się przez plik tymczasowy i jego
podmianę; błędne hasło nie nadpisuje istniejącej bazy. **Eksport** zapisuje
zaszyfrowaną kopię KDBX poprzez systemowy wybór pliku; otwiera się ją tym
samym hasłem głównym. **Przywróć** pozwala wybrać backup KDBX; aplikacja
sprawdza jego integralność, odszyfrowuje go przed podmianą i prosi o
potwierdzenie zastąpienia bieżącej bazy. Przed przywróceniem tworzy kopię
bezpieczeństwa aktualnej bazy w katalogu sejfu. Starsze backupy bez szybkich
akcji pozostają obsługiwane. Trzymaj kopie zapasowe: odinstalowanie aplikacji usuwa
lokalny sejf. Androidowy automatyczny backup aplikacji jest wyłączony.
Na Androidzie 9 lub nowszym można zaznaczyć **Włącz odblokowanie biometryczne**
podczas tworzenia lub otwierania sejfu hasłem i potwierdzić systemowym
dialogiem. Przy kolejnych uruchomieniach pojawi się automatycznie systemowy
dialog biometryczny. Po jego anulowaniu można użyć hasła głównego albo przycisku
**Odblokuj odciskiem / biometrią**; działa silna biometria obsługiwana przez
telefon, w tym odcisk. Podczas tworzenia i otwierania sejfu wyświetlany jest
animowany wskaźnik postępu.
Hasło główne nadal jest niezbędne jako metoda awaryjna i do otwarcia eksportu.
Telefon przechowuje tylko zaszyfrowaną kopię hasła; klucz Android Keystore
wymaga uwierzytelnienia biometrycznego przy każdym użyciu. Po zmianie
zarejestrowanych danych biometrycznych lub zabezpieczenia telefonu dostęp
biometryczny może przestać działać: wyłącz biometrię w aplikacji, odblokuj
hasłem i włącz ją ponownie. Przycisk **Wyłącz biometrię** usuwa lokalną kopię
hasła i klucz, nie usuwa sejfu.
Przycisk **Zablokuj** zamyka sejf; automatyczna blokada po przejściu w tło
nie jest jeszcze zaimplementowana. Część danych podczas pracy znajduje się
w pamięci procesu. Zrzuty ekranu na Androidzie są dozwolone.
To prototyp, nie audytowany menedżer haseł.

Obsługę KDBX zapewnia `pt.KeePassLibStd`, nieoficjalny port KeePassLib na
licencji GPL-2.0-or-later; informacje o źródłach i licencji:
https://github.com/panteam-net/pt.KeePassLibStd oraz https://keepass.info/.

## Budowanie w PowerShell

Wymagane: .NET 10 SDK z `dotnet workload install android`, Android SDK oraz
JDK 21. Przykład dla lokalnej instalacji Android Studio:

```powershell
$env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
dotnet build .\PassMgr.Android\PassMgr.Android.csproj -p:AndroidSdkDirectory="$env:ANDROID_HOME" -p:JavaSdkDirectory="$env:JAVA_HOME"
```

## Debugowanie Wi-Fi

1. Połącz telefon i komputer z tą samą siecią, w telefonie włącz opcje
   programisty i debugowanie bezprzewodowe.
2. W PowerShell ustaw `$adb = "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe"`.
   Otwórz „Sparuj urządzenie przy użyciu kodu parowania” i użyj:
   `& $adb pair ADRES_IP:PORT_PAROWANIA`. Podaj kod z telefonu na żądanie.
3. W razie potrzeby połącz przez `& $adb connect ADRES_IP:PORT_DEBUGOWANIA`;
   port debugowania jest widoczny na głównym ekranie debugowania bezprzewodowego
   i może być inny niż port parowania.
4. Sprawdź `& $adb devices -l`, a następnie wybierz konkretny identyfikator
   z listy (ważne, gdy telefon jest widoczny pod kilkoma adresami) i zainstaluj:
   `& $adb -s IDENTYFIKATOR install -r .\PassMgr.Android\bin\Debug\net10.0-android\pl.passmgr.app-Signed.apk`.

Parowanie ADB jest niezależne od parowania BLE z kodem wyświetlanym na donglu.
