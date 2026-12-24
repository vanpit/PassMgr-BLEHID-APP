# PassMgr — aplikacja startowa

Prototyp Android / Avalonia dla protokołu BLE v1 z `..\PassMgr_BLE_iface\docs\protocol.md`.
Aplikacja skanuje wyłącznie na pierwszym planie, utrzymuje jedno aktywne
połączenie GATT i ponawia połączenie z zapamiętanym donglem po rozłączeniu.
Po przejściu do innej aplikacji utrzymuje gotowe połączenie przez 120 sekund,
bez skanowania, łączenia, automatycznego przełączania i rozpoczynania nowych
transmisji. Trwające wysyłanie tekstu jest zatrzymywane i nie jest wznawiane.
Po powrocie przed upływem tego czasu połączenie jest zachowywane, o ile nadal
działa; w przeciwnym razie aplikacja łączy się ponownie. Wyłączenie ekranu,
blokada telefonu, ręczna blokada sejfu i zniszczenie aktywności powodują
natychmiastowe rozłączenie. Android może uśpić lub zakończyć proces w tle:
bez wybudzania urządzenia rozłączenie może nastąpić później, ale po powrocie
aplikacja sprawdza rzeczywisty czas i nie zachowuje połączenia po limicie.
Po powrocie wznowienie następuje po odblokowaniu telefonu i sejfu oraz
przyznaniu wymaganych uprawnień Bluetooth. Ręczne odblokowanie sejfu hasłem
lub biometrią również ponawia połączenie. Przyczyny zatrzymania, wstrzymania
i wznowienia BLE są zapisywane w logcat pod tagiem `PassMgr.BLE`.
Pozostałe zapamiętane dongle monitoruje przez reklamy BLE z UUID usługi PassMgr;
bez aktywnego połączenia automatyczny wybór czeka około 1500 ms i porównuje
średnie RSSI z tego okna skanowania, bez bonusu i bez korekcji GATT.
Przez pierwsze 5 s po takim połączeniu bonus aktywnego dongla wynosi 3 dB.
Świeże, porównywalne pary pomiarów potwierdzające 2 s przewagi pozwalają
na jedną korektę bez czekania na cooldown. Po korekcie obowiązują zwykłe
zasady: bonus 8 dB, 3 s potwierdzonej przewagi i co najmniej 10 s między
automatycznymi przełączeniami.

Podczas połączenia sygnał każdego dongla jest wygładzany (EMA, α = 0,3).
Jeśli jest świeży skan tego samego dongla, pierwsze trzy odczyty GATT służą
do wyrównania skali pomiarów na czas połączenia. Ręczny wybór i ponowne
łączenie po utracie GATT nie muszą czekać na cooldown.
Logi wyboru są dostępne przez `adb logcat -s PassMgr.BLE.Selection:I`:
`initial-scan` pokazuje średnie RSSI, liczbę próbek i wynik wyboru,
`decision` podaje powód utrzymania lub przełączenia połączenia,
`sources` pokazuje różnicę GATT minus skan (`delta`) i odstęp `gapMs`,
a `normalization` pokazuje korektę stosowaną tylko w selektorze.

Android 12+
wymaga uprawnień do wyszukiwania i łączenia urządzeń w pobliżu, starsze wersje
również uprawnienia lokalizacji (oraz włączonej lokalizacji). Bluetooth musi być
włączony. Na pierwszym planie skanowanie jest utrzymywane między próbami
połączenia; po utracie sesji GATT aplikacja zamyka ją i czeka na świeżą
reklamę danego dongla oraz krótki, ograniczony odstęp przed kolejną próbą.
Powtarzające się błędy są widoczne w statusie, a kody GATT także w dzienniku
Androida. Koło zębate w karcie dongla otwiera menedżer: skanowanie, jawne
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
Karta aktywnego połączenia pokazuje wersje protokołu otrzymane od dongla.

Przycisk trybiku przy każdym zapisanym donglu otwiera jego osobne **Ustawienia
dongla**. Dla zapamiętanego firmware starszego niż EXT 1.4 przycisk jest
nieaktywny; wersja nieznana jest sprawdzana dopiero po zwykłym połączeniu i
uwierzytelnieniu, bez uruchamiania parowania. Odczyt konfiguracji i lista
parowań używają odpowiednio `deviceSettingsGet` dla grup `usb`, `bootloader`,
`pairing` oraz stronicowanego `bondedDevicesGet`; aplikacja nie dopisuje tych
danych do ustawień globalnych.

Przycisk **Diagnostyka** otwiera raport ośmiu sekcji CDC. Odczyt następuje
po otwarciu oraz po wybraniu **Odśwież**; raport można skopiować. Niedostępne
sekcje i pola są oznaczane zamiast zastępowania ich zerami. Raport pokazuje
wersję firmware i dostępne wersje protokołów, jeśli dongiel je udostępnia.
Diagnostyka nie zeruje liczników ani nie zmienia ustawień dongla.

VID i PID edytuje się jako cztery cyfry HEX (wartości `0001`–`FFFE`). Zmiany
oraz blokady pozostają lokalne do czasu wybrania **Zapisz**; **Anuluj** je
odrzuca. Blokada zdalnego wejścia w bootloader jest odwrotnością firmware’owego
`remoteBootloaderEnabled`, a blokada nowych parowań odpowiada bezpośrednio
`pairingLocked`. Zapis obejmuje tylko zmienione pola i grupy; po częściowym
błędzie aplikacja ponownie odczytuje stan dongla, aby umożliwić bezpieczne
ponowienie. Zmiana VID/PID wymaga ręcznego odłączenia i ponownego podłączenia
USB; aplikacja nie restartuje dongla. Należy używać wyłącznie VID/PID, do
których używania ma się uprawnienia.

Rozwijana lista parowań pokazuje adres BLE, opcjonalną nazwę i bieżące
połączenie. Każde usunięcie wymaga potwierdzenia i przekazuje firmware’owy
`bondId`, nie sam adres. Usunięcie aktywnego parowania zamyka połączenie i
wymaga ponownego parowania; jeśli blokada parowania jest włączona, należy ją
najpierw wyłączyć na donglu. Usunięcie parowania działa natychmiast i nie jest
cofane przez przyciski **Zapisz** ani **Anuluj**.

Wersja aplikacji jest określona w `Directory.Build.props`. Android VersionCode
jest wyliczany jako `major * 10000 + minor * 100 + patch` (minor i patch
poniżej 100) i musi rosnąć z każdą aktualizacją.

Lista i tryb wyboru są przechowywane lokalnie w preferencjach aplikacji;
klucze parowania pozostają w Androidzie, a ustawienie `allowBackup=false`
wyklucza je z backupów aplikacji. Usunięcie dongla w aplikacji nie usuwa
systemowego powiązania Bluetooth — w razie potrzeby usuń je ręcznie w
ustawieniach Bluetooth Androida.

W menedżerze pod kołem zębatym można włączyć lub wyłączyć blokowanie zrzutów
i nagrywania ekranu. Ochrona jest domyślnie włączona, dotyczy całej aplikacji
i jest zapamiętywana w lokalnych preferencjach Androida niezależnie od bazy.
Każde zablokowanie i pomyślne odblokowanie sejfu ponownie włącza ochronę.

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
albo wygeneruj hasło 20-znakowe. Krótkie naciśnięcie przycisku generatora
używa ustawień bieżącego wpisu; przytrzymanie przez około 600 ms otwiera
konfigurację długości i puli znaków. Ustawienia są zapisywane przy wpisie
w szyfrowanej bazie dopiero po zapisaniu formularza; brak własnych ustawień
oznacza konfigurację domyślną. Jeśli ustawienia wpisu są uszkodzone, aplikacja
informuje o tym przy otwarciu sejfu i używa domyślnych ustawień bez zmiany
oryginalnego pola. Aby je zastąpić, zatwierdź ustawienia generatora i zapisz
formularz wpisu. Wyszukiwarka filtruje nazwę i login.
Rozwiń kartę, aby usunąć wpis lub wybrać przypisany schemat wpisywania.
Każdemu wpisowi można przypisać do pięciu schematów; panel **Akcja**
udostępnia cały katalog, również schematy **Login** i **Login + ENTER**.
Definicje, kolejność i domyślne przypisania nowych wpisów są przechowywane
w szyfrowanej bazie. Przy otwarciu aplikacja dodaje brakujące, jeszcze
nieimportowane schematy fabryczne bez nadpisywania istniejących definicji.
Kolejność przypiętych przycisków można zmieniać osobno w każdym wpisie:
przytrzymaj przycisk przez około 500 ms, przeciągnij go poziomo i puść.
Przeciąganie działa także bez dongla i dla nieaktywnych schematów; nie
uruchamia wpisywania. Przewijanie rozpoczęte przed przytrzymaniem anuluje
gest, a przerwanie przeciągania (np. przejście w tło) przywraca kolejność.
Zmiana jest zapisywana jednorazowo po puszczeniu; błąd zapisu przywraca
poprzedni układ i wyświetla komunikat. Edycja wpisu zachowuje kolejność,
usuwa odznaczone schematy i dopisuje nowe na końcu. Katalog w panelu
**Akcja**, górne szybkie akcje i domyślne przypisania pozostają bez zmian.
W formularzu dodawania i edycji lista **Schematy wpisywania** jest domyślnie
zwinięta. Kliknięcie belki z bieżącym licznikiem zaznaczeń rozwija lub zwija
listę bez zmiany wyborów.
Przez **Edytuj wpis** można zmienić nazwę, login lub hasło. Opcja **Zmień
hasło** generuje nowe hasło zgodnie z ustawieniami danego wpisu; po zapisaniu
wpisu hasło sprzed tej operacji
pozostaje w szyfrowanej bazie jako pole `PassMgr.PreviousPassword`. Kolejne
generowanie i zapis zastępują je poprzednim aktualnym hasłem. Ręczna edycja
hasła nie zmienia tego zapisanego pola: przycisk **Stare hasło** wysyła hasło
sprzed ostatniej zapisanej zmiany przez generator, bez TAB ani ENTER.
Pod panelem dongla dostępnych jest do pięciu szybkich akcji. Naciśnij **+**,
aby utworzyć sekwencję kroków KEY, SHORTCUT, DELAY lub TEXT. Przytrzymaj
przycisk akcji, aby ją edytować albo usunąć. Edytor zmniejsza dostępną
wysokość zgodnie z obszarem klawiatury ekranowej Androida; stopka pozostaje
nad klawiaturą, a lista kroków jest niezależnie przewijalna.
Suwak DELAY zmienia wartość po poziomym przeciągnięciu; samo dotknięcie
ani pionowe przewijanie jej nie zmienia. Wartość można też wpisać liczbowo.
Tymczasowa diagnostyka DELAY działa także w buildzie Release. Aby zebrać log,
podłącz Androida przez ADB i uruchom `adb logcat -v time -s PASSMGR_DELAY:I`,
następnie otwórz edytor i odtwórz problem przez przewijanie lub dotykanie
okolic suwaka. Log zawiera identyfikatory kroków, wartości opóźnień, wymiary
oraz zdarzenia i współrzędne wskaźnika, ale nie zawiera treści akcji ani haseł.
Wykonanie wymaga połączenia z
donglem; aplikacja sprawdza jego zgłoszone możliwości przed wysłaniem całej
sekwencji. Dla rozszerzenia 1.2 pobiera również `macroCapabilities`, nawet
jeżeli operacja nie figuruje w `info.operations`; bazowe `protocolVersion`
pozostaje wtedy równe `1.0`. Wyniki operacji są wyświetlane we wspólnym
obszarze pod statusem połączenia dongla: sukcesy na turkusowo, informacje na niebiesko,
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

Po połączeniu porównaj identyfikator dongla w aplikacji z jego wyświetlaczem.
W razie rozłączenia lub przekroczenia czasu wynik może być nieznany — sprawdź
komputer przed ponowną próbą. Tekst jest ograniczony do drukowalnego ASCII i
komputer musi używać układu klawiatury US. Login i hasło muszą mieścić się
w limitach protokołu, w tym łącznym limicie długości polecenia BLE.

## Wyślij tekst

**[Pełna specyfikacja formatu `{{@SRT:...}}`, klawisze i przykłady (PL / EN)](./shortcuts.md)**

Na Androidzie można też wybrać **Udostępnij** w innej aplikacji i wskazać
PassMgr. Po odblokowaniu sejfu tekst trafia do szuflady bez odczytu schowka.
Jeśli otwarta szuflada zawiera inny tekst, aplikacja zapyta o jego zastąpienie.
Udostępnienie nie wysyła tekstu automatycznie; działa także bez połączenia
z donglem. Obsługiwany jest tekst i HTML, nie pliki ani obrazy. Oczekujący
tekst jest przechowywany tylko w pamięci i można go odrzucić na ekranie
odblokowania.

1. Połącz dongiel i sprawdź jego identyfikator. Dotknij wyśrodkowanego
   uchwytu na dole ekranu, aby otworzyć szufladę. Ponowne dotknięcie lub
   systemowy przycisk Back ją zamyka, ale nie podczas transmisji.
2. Przy otwarciu aplikacja domyślnie próbuje pobrać tekst ze schowka.
   Stan automatycznego wklejania jest zapamiętywany po ponownym uruchomieniu
   aplikacji i telefonu; długie, około półsekundowe przytrzymanie ikony
   schowka włącza lub wyłącza tę funkcję (akcentowy kolor oznacza, że jest
   włączona). Długie przytrzymanie nie wkleja tekstu. Gdy funkcja jest
   wyłączona, otwarcie szuflady nie odczytuje schowka i pozostawia pole bez
   zmian. Krótkie kliknięcie ikony zawsze ręcznie wkleja bieżącą zawartość.
   Import tekstu przez Androidowe **Udostępnij** pozostaje niezależny od tego
   ustawienia. Samo otwarcie lub wklejenie nie wysyła danych.
   Automatyczny import nie nadpisuje treści skopiowanej z bufora odbiorczego
   (jest rozpoznawana przez HMAC) ani tekstu zmienionego podczas odczytu.
   Jeśli odczyt Avalonia nie zwróci tekstu, Android próbuje odczytu natywnego.
   Diagnostyka tej próby w logcat (`PassMgr.Clipboard`) podaje fokus okna,
   dostępność schowka, liczbę elementów, typy MIME i wynik bez treści tekstu.
   Android 10 i nowsze ograniczają dostęp aplikacji bez fokusu okna.
3. Przycisk `{ }` włącza lub wyłącza interpretację znaczników, np.
   `{{@SRT:ENTER}}` lub `{{@SRT:WIN+R}}`. Przy każdym otwarciu szuflady
   interpretacja jest **włączona**; edycja i wklejanie nie zmieniają
   przełącznika. Po wyłączeniu znaczniki są wysyłane jako tekst. Przycisk
   `?` pokazuje klawisze, modyfikatory i DELAY dostępne w połączonym donglu.
   Przycisk ENTER między odbiornikiem a `{ }` opcjonalnie naciska ENTER po
   całej transmisji, niezależnie od interpretacji znaczników. Nie dodaje
   kolejnego, jeśli ostatnim naciśniętym klawiszem jest już ENTER. Ustawienie
   jest domyślnie wyłączone i zapamiętywane; nie zmienia tekstu ani schowka.
4. Suwak ustawia odstęp między naciśnięciami, także wewnątrz tekstu:
   5–50 ms co 5 ms dla zgodnego dongla, a dla starszego 10–50 ms. Firmware
   z obsługą MAX udostępnia dodatkowo 0 ms, bez sztucznej przerwy między
   raportami HID. Domyślna wartość to 10 ms; ostatni wybór jest zapamiętywany
   niezależnie od globalnej
   szybkości wpisywania oraz zmiany treści, zamknięcia szuflady i restartu.
   Jeśli zapamiętany odstęp nie jest obsługiwany, aplikacja dostosowuje go
   do możliwości dongla bez nadpisywania preferencji. Możliwości są
   pobierane przy połączeniu; brak obsługi polecenia lub
   brak odpowiedzi powoduje jednorazowe przyjęcie minimum 10 ms. Tylko zmiana
   suwaka zapisuje nową preferencję. Poprzedni interwał
   dongla jest przywracany po operacji; po rozłączeniu aplikacja próbuje go
   przywrócić po ponownym połączeniu.
5. Ustaw fokus w docelowym oknie na komputerze i nie zmieniaj go do końca
   operacji. Po dotknięciu **Wyślij** aplikacja sprawdza całą zawartość i
   możliwości dongla, po czym natychmiast rozpoczyna wysyłanie — nie ma
   dodatkowego potwierdzenia. Przycisk wymaga niepustego tekstu i połączenia.
   CR, LF i CRLF stają się ENTER, a TAB klawiszem TAB; spacje, wcięcia i
   puste linie pozostają. Dopuszczalne są drukowalne ASCII, CR, LF, TAB oraz
   polskie litery, wysyłane jako skróty z `RALT` (dla wielkich także `SHIFT`),
   również przy wyłączonej interpretacji. Dongiel musi obsługiwać `RALT`;
   komputer musi używać układu zgodnego z US HID, a dla polskich liter
   obsługującego odpowiednie kombinacje z prawym Alt, np. Polski programisty.
6. Pasek, procent i licznik pokazują postęp potwierdzonych fragmentów,
   liczony według długości tekstu źródłowego, także znaczników `@SRT`.
   **STOP** zatrzymuje wysyłanie kolejnych fragmentów i wysyła anulowanie,
   jeśli dongiel je obsługuje; bieżący fragment może już częściowo zostać
   wpisany. Podczas transmisji edycja, przełączanie dongla i inne operacje
   wysyłania są zablokowane. Po zakończeniu, zatrzymaniu lub błędzie tekst
   pozostaje w polu.

Długie teksty są dzielone bez dodawania ENTER między fragmentami.
Niedozwolony znak lub błędna sekwencja blokuje transmisję i powoduje
komunikat z pozycją; niezgodność możliwości dongla również jest zgłaszana.
Jeśli przez 30 sekund po wysłaniu fragmentu nie nadejdzie odpowiedź,
aplikacja przerywa operację i zgłasza timeout. Po rozłączeniu, STOP lub
błędzie wynik bieżącego fragmentu może być nieznany — **sprawdź komputer
przed ponowieniem**. Aplikacja nie wznawia ani nie powtarza transmisji
automatycznie; wysyłany tekst nie jest zapisywany w ustawieniach ani logach.

### Przykład z ChatGPT

Poproś ChatGPT o wygenerowanie tekstu lub makra według
[instrukcji dla modeli LLM](./shortcuts.md#instrukcja-dla-modeli-llm).
Na przykład poproś o tekst ASCII do Notatnika Windows wraz z jego otwarciem
przez WIN+R. Skopiuj odpowiedź do schowka, otwórz szufladę, sprawdź
zawartość i włączony `{ }`, a następnie ustaw fokus na pulpicie Windows
i dotknij **Wyślij**. Zweryfikuj wygenerowane polecenia przed wykonaniem;
nie wklejaj do usług LLM haseł ani innych poufnych danych.

## Ręczny kanał odbiorczy USB CDC 1.4

Połącz autoryzowany dongiel przez BLE i włącz odbiornik w aplikacji. Na
komputerze podłączonym do dongla uruchom jeden ze statycznych przykładów:

```powershell
.\scripts\send_usb_rx.ps1
```

```bash
bash ./scripts/send_usb_rx.sh
```

Polecenia uruchamiaj z katalogu `PassMgr_app`. PowerShell korzysta ze
wspólnego pomocnika wykrywania portu; Bash wymaga Linuksa, `python3`, dostępu do sysfs
oraz uprawnień do portu CDC. Oba wysyłają wyłącznie statyczny znacznik
`PASSMGR-USB-ACK-TEST`, wykrywają dokładnie jeden dongiel i wymagają
odpowiedzi `PASSMGR-PONG 1.4`.

Ramka `PASSMGR-RX 1 <liczba_bajtów>\n` zawiera następnie dokładnie tyle
bajtów UTF-8. Port pozostaje otwarty z DTR do odebrania odpowiedzi lub
upływu 5000 ms. **ACK** potwierdza przyjęcie kompletnej wiadomości przez
dongiel, a nie jej odczyt przez aplikację przez BLE: sprawdź bufor odbiorczy.
**NAK** oznacza odrzucenie ramki i podaje przyczynę. Brak ACK/NAK lub
nieprawidłowy ACK oznacza **nieznany wynik**, nie jednoznaczne odrzucenie;
przed ewentualnym ponowieniem sprawdź bufor. Skrypty nie retransmitują
automatycznie. Pełne znaczenie kodów oraz ograniczenia opisuje
[specyfikacja protokołu](../PassMgr_BLE_iface/docs/protocol.md#usb-cdc-reverse-text-channel-extension-14).

## Sygnalizacja LED na donglu

PassMgr 0.8.14 lub nowszy pokazuje sekcję **Sygnalizacja LED** dla dongla
zgłaszającego obsługę konfiguracji w firmware 0.2.2 (YOLO-10). Zaznacz
**Włącz status LED** wyłącznie na egzemplarzu z potwierdzoną diodą RGB APA102
i kliknij **Zapisz**. Jest to ustawienie konkretnego dongla, domyślnie
wyłączone. Suwak 1–100% zmienia tylko wartość roboczą do momentu zapisania;
domyślna jasność to 10%. Po pierwszym włączeniu i zapisaniu przycisk
**Zidentyfikuj dongla** działa również przy wyłączonej zwykłej sygnalizacji.

## AI Shell i LM Studio

Wpisz adres dostępny z telefonu, np. `http://192.168.1.100:1234`; aplikacja
odpyta `/v1/models`. `localhost` na telefonie oznacza telefon, nie komputer z
LM Studio. Serwer musi akceptować połączenia z sieci, a zapora je przepuszczać.

Wskaźnik kontekstu pokazuje przybliżone zużycie z ostatniej odpowiedzi modelu
oraz pojemność załadowanej instancji z `/api/v1/models`. Po dopisaniu wyniku
terminala lub zapytania oznaczenie „poprz.” wskazuje, że pomiar nie obejmuje
najnowszych danych; „~” oznacza szacunek.
Niedostępność tych informacji nie blokuje pracy AI Shell.

Opcja **Ukryj komunikaty TECHNICAL** w konfiguracji jest domyślnie włączona
i zapamiętywana na Androidzie. Filtruje wyłącznie listę wyświetlaną w rozmowie,
bez pustych ramek i odstępów; wyłączenie opcji przywraca pełną historię.
Komunikaty pozostają w źródłowej historii i diagnostyce.

HTTP nie szyfruje promptów ani klucza API — korzystaj z niego wyłącznie w
zaufanej sieci lokalnej. Android dopuszcza połączenia HTTP w całej aplikacji,
ponieważ adres lokalnego serwera jest wybierany przez użytkownika. HTTPS nadal
wymaga certyfikatu poprawnie zweryfikowanego przez system. Po błędzie szczegóły
endpointu, kodu HTTP i wyjątku są widoczne w rozmowie AI Shell; klucz API jest
ukrywany.

Na Androidzie klucz API jest zapisywany po wybraniu **Połącz** w oddzielnym
magazynie szyfrowanym kluczem Android Keystore. Wyczyszczenie pola i ponowne
wybranie **Połącz** usuwa zapisany klucz. Klucz nie jest częścią eksportu sejfu.

Po połączeniu wybierz powłokę, ustaw fokus w jej terminalu i wybierz
**Inicjalizuj środowisko**. Potwierdzenie kanałem zwrotnym umożliwia wysyłanie
zadań. Po restarcie terminala lub utworzeniu nowej sesji trzeba zainicjalizować
środowisko ponownie; timeout nie powoduje automatycznego ponowienia polecenia.
Funkcja wykonawcza pozostaje tylko w pamięci powłoki.
W konfiguracji **Czas oczekiwania na wynik polecenia** można ustawić od 30 do
600 sekund co 30 sekund; domyślnie jest to 120 sekund. Ustawienie jest
zapamiętywane i nie zmienia limitów połączenia z modelem ani inicjalizacji.
Po przekroczeniu czasu można czekać dalej lub zakończyć oczekiwanie. Polecenie
może nadal działać na komputerze. Do odebrania jego spóźnionego wyniku nowe
polecenia i ręczny odbiór są blokowane; wynik jest wyświetlany, ale nie jest
przekazywany modelowi. Po rozłączeniu BLE wynik przesłany podczas niedostępności
kanału może zostać utracony, a aplikacja nie może potwierdzić zakończenia
polecenia bez jego znacznika EOT.
Przejściowe błędy transportu HTTP powodują maksymalnie trzy dodatkowe próby
po 1, 2 i 4 sekundach, zawsze z nowym połączeniem. Informacje o próbach są
widoczne jako TECHNICAL. Po wyczerpaniu prób przycisk **Ponów zapytanie do
modelu** ponawia ostatnie zapytanie z zachowaniem historii, bez ponawiania
operacji na komputerze.
Przycisk **ZATRZYMAJ** przerywa bieżącą pracę modelu, ale nie zamyka sesji ani
nie inicjalizuje ponownie środowiska. Jeśli przerwano wpisywanie, usuń z
terminala niekompletny tekst przed wysłaniem kolejnego polecenia. Uruchomione
już polecenie może nadal działać; aplikacja nie wysyła Ctrl+C i blokuje kolejne
operacje do odebrania spóźnionego wyniku.
Podczas oczekiwania na odpowiedź modelu przy polu zadania widoczny jest
animowany wskaźnik „Model pracuje…”.

Powłoka Bash jest przeznaczona dla Linuksa i wymaga `python3`, `base64`,
dostępu do sysfs oraz uprawnień do portu USB CDC dongla. Wynik obejmuje stdout,
stderr i kod zakończenia polecenia. Błędy portu i transmisji są wyświetlane w
terminalu, poza wynikiem dla modelu.
Obie powłoki wymagają USB CDC 1.4 i oczekują ACK/NAK przed zamknięciem
portu. ACK potwierdza przyjęcie przez dongiel, nie dostarczenie wyniku do
aplikacji. Brak lub nieprawidłowy ACK oznacza nieznany wynik transmisji;
sprawdź aplikację i terminal przed ponownym wykonaniem polecenia. Automatyczne
ponawianie nie jest stosowane.

Wynik polecenia wraz ze znacznikiem EOT może mieć najwyżej 32768 bajtów
UTF-8. Przy przekroczeniu limitu aplikacja pokazuje rozmiar wyniku i całej
wiadomości oraz informuje model, że wynik nie został dostarczony w całości.
Model może zaproponować lub wykonać zmodyfikowane polecenie zwracające mniej
danych; identyczne polecenie nie jest ponawiane automatycznie. Zmodyfikowane
polecenie również może wywołać skutki uboczne.

## Sejf i bezpieczeństwo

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
w pamięci procesu. Zrzuty i nagrywanie ekranu są domyślnie blokowane.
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
