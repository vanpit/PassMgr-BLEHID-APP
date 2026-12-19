# PassMgr — format sekwencji klawiaturowych / keyboard sequence format

[Polski](#polski) | [English](#english)

## Polski

Ta specyfikacja dotyczy szuflady **Wyślij tekst** w aplikacji Android, a nie
zapisanych szybkich akcji. Szczegóły obsługi szuflady: [instrukcja aplikacji](./README.md).

### Składnia i interpretacja

Przy włączonym przycisku `{ }` wpis ma postać `{{@SRT:POLECENIE}}`.
Prefiks i nazwy nie rozróżniają wielkości liter. Można umieścić spacje
na początku i końcu polecenia oraz wokół `+`, np. `{{@srt: ctrl + a }}`.
Prefiks musi wystąpić bez spacji w zapisie `{{@SRT:`. Pierwsze `}}` zamyka
sekwencję; nie ma zagnieżdżonych poleceń.

Wszystkie inne klamry, także `{{ENTER}}` i samotne `}}`, są tekstem.
Backslash jest zwykłym znakiem, nie escape'em: `\{{@SRT:ENTER}}` wpisze
backslash i wykona ENTER. Aby wpisać dosłownie ciąg rozpoczynający się od
`{{@SRT:`, wyłącz interpretację przyciskiem `{ }`. W stanie wyłączonym
wszystkie znaczniki są dosłownym tekstem.

### Klawisze

Tabela opisuje nazwy rozpoznawane przez aplikację i bieżący firmware 1.2.
O faktycznej dostępności decydują możliwości połączonego dongla. Każda nazwa
może wystąpić samodzielnie jako `{{@SRT:NAZWA}}` lub jako ostatni klawisz
kombinacji. Litery oznaczają fizyczne klawisze US, bez domyślnego SHIFT.

| Nazwa | Alternatywa | Działanie |
|---|---|---|
| `A`–`Z` | — | Klawisze literowe |
| `0`–`9` | — | Klawisze cyfr |
| `F1`–`F12` | — | Klawisze funkcyjne |
| `ENTER` | — | Enter |
| `TAB` | — | Tabulator |
| `ESC` | — | Escape |
| `BACKSPACE` | — | Backspace |
| `SPACE` | — | Spacja |
| `DELETE` | — | Delete |
| `INSERT` | — | Insert |
| `HOME` | — | Home |
| `END` | — | End |
| `PAGE_UP` | `PAGEUP` | Page Up |
| `PAGE_DOWN` | `PAGEDOWN` | Page Down |
| `ARROW_UP` | `UP` | Strzałka w górę |
| `ARROW_DOWN` | `DOWN` | Strzałka w dół |
| `ARROW_LEFT` | `LEFT` | Strzałka w lewo |
| `ARROW_RIGHT` | `RIGHT` | Strzałka w prawo |
| `WIN` | — | Lewy klawisz GUI / Windows |

### Modyfikatory i kombinacje

| Modyfikator | Klawisz HID |
|---|---|
| `CTRL` | lewy Control |
| `ALT` | lewy Alt |
| `SHIFT` | lewy Shift |
| `WIN` | lewy GUI / Windows |
| `RALT` | prawy Alt / AltGr |

Składnia to `{{@SRT:MODYFIKATOR[+MODYFIKATOR...]+KLAWISZ}}`.
Dozwolony jest jeden lub więcej różnych modyfikatorów z tabeli, w dowolnej
kolejności, oraz jeden klawisz główny z tabeli klawiszy, także `WIN`;
bieżący firmware dopuszcza najwyżej cztery modyfikatory w kombinacji.
Powtórzenie modyfikatora jest błędem. `CTRL`, `ALT`, `SHIFT` i `RALT` nie są
samodzielnymi klawiszami głównymi; `WIN` może nim być. Niedostępne są
niezależne key-down/key-up ani przytrzymanie modyfikatora między akcjami.
Firmware wysyła kombinację jednocześnie, po czym zwalnia wszystkie klawisze.
Efekt zależy od systemu i aktywnej aplikacji.

Przykłady: `{{@SRT:CTRL+A}}`, `{{@SRT:CTRL+C}}`, `{{@SRT:CTRL+V}}`,
`{{@SRT:CTRL+SHIFT+ESC}}`, `{{@SRT:ALT+TAB}}`, `{{@SRT:ALT+F4}}`,
`{{@SRT:WIN+R}}`, `{{@SRT:WIN+E}}`, `{{@SRT:SHIFT+TAB}}`,
`{{@SRT:RALT+A}}` (ą w układzie Polski programisty) i
`{{@SRT:RALT+SHIFT+A}}` (Ą w tym układzie).
Są dostępne tylko wtedy, gdy dongiel zgłasza odpowiednie klawisze i modyfikatory.

### Opóźnienia, tekst i walidacja

- `{{@SRT:DELAY:500}}` dodaje oczekiwanie 500 **ms**. Wartość jest
  liczbą całkowitą z cyfr, od `1` do `5000` włącznie, dodatkowo ograniczoną
  limitem dongla. Nie dodawaj spacji między `DELAY:` a liczbą.
- DELAY jest osobną akcją, niezależną od suwaka odstępu między klawiszami;
  nie zmienia ustawienia interwału. Czas operacji obejmuje również interwały
  klawiszy i opóźnienia komunikacji.
- Dosłowne CRLF to jeden ENTER, a pojedyncze CR lub LF to jeden ENTER.
  Dosłowny TAB staje się akcją TAB, nie spacjami. Kolejne puste linie,
  tabulatory, spacje, wcięcia oraz końcowy znak nowej linii są zachowane.
  Nie jest dodawany końcowy ENTER, którego nie ma w źródle.
- Tekst może zawierać drukowalne ASCII `0x20`–`0x7E` oraz CR, LF i TAB.
  Polskie litery ą, ć, ę, ł, ń, ó, ś, ź i ż (także wielkie oraz zapisane
  w postaci dekomponowanej) są automatycznie wysyłane jako skróty z `RALT`,
  niezależnie od ustawienia interpretacji. Wielkie litery dodają `SHIFT`. Wymagają
  firmware obsługującego `RALT`; przy braku tej możliwości aplikacja blokuje
  całą transmisję i prosi o aktualizację firmware. Inne znaki spoza ASCII,
  emoji i nieobsługiwane znaki sterujące są odrzucane — nic nie jest
  transliterowane ani usuwane. Dla ASCII komputer musi mieć układ zgodny
  z US HID, a dla polskich liter dodatkowo obsługujący ich kombinacje z
  prawym Alt, np. Polski programisty. Inne układy mogą dać inne znaki.
- Cała zawartość jest sprawdzana przed pierwszym fragmentem, również przy
  wyłączonej interpretacji. Nieobsługiwane znaki są zgłaszane z pozycjami;
  nieznana nazwa, powtórzony lub nieznany modyfikator, błędny DELAY,
  niedomknięty prefiks albo brak możliwości dongla powodują błąd przed
  transmisją. Pozycje są liczone od 1 w jednostkach UTF-16.

### Wersje i podział

Przesyłanie wymaga połączonego dongla obsługującego `setConfig`. Dla
rozszerzeń starszych niż 1.2 aplikacja dopuszcza jako klawisze tylko ENTER
i TAB; od 1.1 dostępny jest także DELAY, w granicach zgłoszonego limitu.
Kombinacje wymagają 1.2, obsługi skrótów oraz zgłoszonych klawiszy i
modyfikatorów. Bazowe `protocolVersion` może nadal wynosić `1.0`: aplikacja
sprawdza wersję rozszerzenia i możliwości. Przycisk `?` w szufladzie pokazuje
możliwości aktualnego dongla.

Aplikacja dzieli tekst automatycznie na kolejne potwierdzane żądania:
maksymalnie 20 naciśnięć na fragment, dodatkowo z uwzględnieniem limitów
liczby akcji, pola tekstowego i zserializowanego komunikatu oraz MTU BLE.
W bieżącym firmware limity pola i sekwencji wynoszą odpowiednio 256 bajtów
i 32 akcje, lecz mniejsze limity dongla lub połączenia mają pierwszeństwo.
W szufladzie każde żądanie musi zmieścić się w pojedynczym zapisie BLE;
fragmentacja protokołu nie zwiększa tego limitu. Kombinacja nie jest
rozdzielana, DELAY stanowi osobny fragment, a granica fragmentów nie dodaje
ENTER. Następny fragment jest wysyłany dopiero po potwierdzeniu ukończenia
poprzedniego. Suwak oferuje 5–50 ms co 5 ms, lecz firmware odrzuca 5 ms:
efektywnie dostępne jest 10–50 ms, domyślnie 10 ms.

### Przykłady do skopiowania

Skopiuj zawartość przykładu bez dodatkowego końca linii, jeśli nie chcesz
wykonać dodatkowego ENTER. Przykłady ze znacznikami wymagają włączonego
`{ }` i kompatybilnego dongla. Przed wysłaniem ustaw fokus wskazany poniżej.

**Zwykły tekst**, fokus w polu tekstowym:

`Hello, world!`

**Tekst wielowierszowy**, fokus w edytorze — ENTER tylko między wierszami:

`First line{{@SRT:ENTER}}Second line{{@SRT:ENTER}}Third line`

**Kombinacje**, fokus w edytorze (zaznacz wszystko, skopiuj i przejdź dalej):

`{{@SRT:CTRL+A}}{{@SRT:CTRL+C}}{{@SRT:ALT+TAB}}`

**Notatnik Windows** — dostępny pulpit, brak otwartego okna Uruchom:

`{{@SRT:WIN+R}}{{@SRT:DELAY:1000}}notepad{{@SRT:ENTER}}{{@SRT:DELAY:1500}}Hello from PassMgr`

**PowerShell**, fokus w gotowej konsoli:

`Write-Output 'Hello from PassMgr'{{@SRT:ENTER}}{{@SRT:DELAY:500}}Get-Date{{@SRT:ENTER}}`

**Bash**, fokus w gotowym terminalu:

`printf 'Hello from PassMgr\n'{{@SRT:ENTER}}{{@SRT:DELAY:500}}pwd{{@SRT:ENTER}}`

**Tekst, skróty i opóźnienia**, fokus w edytorze:

`First{{@SRT:ENTER}}{{@SRT:DELAY:500}}Second{{@SRT:CTRL+A}}{{@SRT:CTRL+C}}`

Czasy uruchamiania programów różnią się między komputerami: w razie potrzeby
wydłuż DELAY do maksymalnie 5000 ms. Makra wykonują akcje w aktywnym oknie;
przejrzyj je przed wysłaniem.

### Instrukcja dla modeli LLM

Generuj wyłącznie zawartość do wklejenia w **Wyślij tekst** PassMgr, bez
ogrodzeń Markdown i objaśnień w wyniku. Używaj drukowalnego ASCII, polskich
liter, CR/LF i TAB; polskie litery są automatycznie mapowane przez `RALT`
również przy wyłączonej interpretacji. Dongiel musi zgłaszać obsługę `RALT`.
Komputer docelowy musi używać układu zgodnego z US HID, a dla polskich
liter np. układu Polski programisty. Przy włączonej interpretacji
zapisuj akcje jako `{{@SRT:NAZWA}}`, `{{@SRT:MODYFIKATOR+KLAWISZ}}` lub
`{{@SRT:DELAY:liczba_ms}}`. Nazwy nie rozróżniają wielkości liter; spacje
wokół `+` są dozwolone. Klawisze: `A`–`Z`, `0`–`9`, `F1`–`F12`, `ENTER`,
`TAB`, `ESC`, `BACKSPACE`, `SPACE`, `DELETE`, `INSERT`, `HOME`, `END`,
`PAGE_UP`/`PAGEUP`, `PAGE_DOWN`/`PAGEDOWN`, `ARROW_UP`/`UP`,
`ARROW_DOWN`/`DOWN`, `ARROW_LEFT`/`LEFT`, `ARROW_RIGHT`/`RIGHT`, `WIN`.
Modyfikatory to `CTRL`, `ALT`, `SHIFT`, `WIN`, `RALT`: od jednego do
czterech różnych, po nich jeden klawisz. DELAY przyjmuje cyfry `1`–`5000` ms, bez spacji po
dwukropku. Nie używaj starego `{{ENTER}}` ani backslasha jako escape'u;
dosłowny prefiks `{{@SRT:` wymaga wyłączenia interpretacji. Każdy
rzeczywisty koniec wiersza lub TAB wykonuje ENTER lub TAB: nie dodawaj ich
przypadkowo, zwłaszcza na końcu. Skróty wymagają dongla 1.2 z odpowiednimi
możliwościami, DELAY co najmniej 1.1. Użytkownik powinien sprawdzić wynik
i ustawić fokus przed wysłaniem.

## English

This specification applies to the Android **Send text** drawer, not saved
quick actions. See the [app instructions](./README.md) (in Polish).

### Syntax and interpretation

With `{ }` enabled, a command is `{{@SRT:COMMAND}}`. The prefix and names
are case-insensitive. Whitespace is allowed around the command and `+`, e.g.
`{{@srt: ctrl + a }}`; the prefix itself must be exactly `{{@SRT:` apart
from case. The first `}}` closes the command; nesting is not supported.

All other braces, including `{{ENTER}}` and a lone `}}`, are literal text.
A backslash is literal, not an escape: `\{{@SRT:ENTER}}` types a backslash
and executes ENTER. To type a literal string beginning `{{@SRT:`, disable
interpretation using `{ }`. When disabled, all markers are literal text.

### Keys

The table lists names understood by the app and current 1.2 firmware.
Actual availability depends on the connected dongle's reported capabilities.
Any name can be used alone as `{{@SRT:NAME}}` or as the final key of a
combination. Letters denote physical US keys and do not imply SHIFT.

| Name | Alias | Action |
|---|---|---|
| `A`–`Z` | — | Letter keys |
| `0`–`9` | — | Digit keys |
| `F1`–`F12` | — | Function keys |
| `ENTER` | — | Enter |
| `TAB` | — | Tab |
| `ESC` | — | Escape |
| `BACKSPACE` | — | Backspace |
| `SPACE` | — | Space |
| `DELETE` | — | Delete |
| `INSERT` | — | Insert |
| `HOME` | — | Home |
| `END` | — | End |
| `PAGE_UP` | `PAGEUP` | Page Up |
| `PAGE_DOWN` | `PAGEDOWN` | Page Down |
| `ARROW_UP` | `UP` | Up arrow |
| `ARROW_DOWN` | `DOWN` | Down arrow |
| `ARROW_LEFT` | `LEFT` | Left arrow |
| `ARROW_RIGHT` | `RIGHT` | Right arrow |
| `WIN` | — | Left GUI / Windows key |

### Modifiers and combinations

| Modifier | HID key |
|---|---|
| `CTRL` | Left Control |
| `ALT` | Left Alt |
| `SHIFT` | Left Shift |
| `WIN` | Left GUI / Windows |
| `RALT` | Right Alt / AltGr |

Use `{{@SRT:MODIFIER[+MODIFIER...]+KEY}}`: one or more distinct modifiers
from the table, in any order, followed by one main key from the key table,
including `WIN`; current firmware permits at most four modifiers per combination.
Duplicate modifiers are invalid. `CTRL`, `ALT`, `SHIFT`, and `RALT`
cannot be standalone main keys; `WIN` can. There are no independent
key-down/key-up actions or held modifiers across actions. Firmware sends a
combination simultaneously and then releases all keys. The target OS and
active application determine its effect.

Examples: `{{@SRT:CTRL+A}}`, `{{@SRT:CTRL+C}}`, `{{@SRT:CTRL+V}}`,
`{{@SRT:CTRL+SHIFT+ESC}}`, `{{@SRT:ALT+TAB}}`, `{{@SRT:ALT+F4}}`,
`{{@SRT:WIN+R}}`, `{{@SRT:WIN+E}}`, `{{@SRT:SHIFT+TAB}}`,
`{{@SRT:RALT+A}}` (ą with the Polish programmers' layout), and
`{{@SRT:RALT+SHIFT+A}}` (Ą with that layout).
They require the dongle to report the corresponding keys and modifiers.

### Delays, text, and validation

- `{{@SRT:DELAY:500}}` waits 500 **ms**. The value is an integer written
  in digits, from `1` through `5000` inclusive, further limited by the dongle.
  Do not put whitespace between `DELAY:` and the number.
- DELAY is a separate action, independent of the per-key interval slider; it
  does not change that setting. Key intervals and communication overhead also
  contribute to the elapsed time.
- Literal CRLF becomes one ENTER; a lone CR or LF becomes one ENTER.
  A literal TAB becomes TAB, not spaces. Consecutive blank lines, tabs,
  spaces, indentation, and a final newline are preserved. No final ENTER is
  added unless present in the input.
- Text permits printable ASCII `0x20`–`0x7E`, CR, LF, and TAB. Polish letters
  ą, ć, ę, ł, ń, ó, ś, ź, ż (including uppercase and decomposed forms) are
  automatically sent as `RALT` shortcuts, regardless of interpretation;
  uppercase letters add `SHIFT`. Firmware must support `RALT`; otherwise the
  app blocks the entire transfer and asks for a firmware update. Other
  non-ASCII characters, emoji, and unsupported controls are rejected, not
  transliterated or removed. The target must use a US-compatible HID layout
  for ASCII and one that also supports the corresponding right Alt combinations
  for Polish letters, such as Polish programmers'. Other layouts may produce
  different characters.
- The entire input is validated before the first chunk, even with
  interpretation disabled. Unsupported characters are reported with
  positions. Unknown keys, unknown or duplicate modifiers, invalid DELAY,
  an unclosed prefix, or unsupported dongle capabilities prevent sending.
  Positions are 1-based UTF-16 code units.

### Versions and chunking

Sending requires a connected dongle supporting `setConfig`. For extensions
older than 1.2, the app permits only ENTER and TAB as keys; DELAY is also
available from 1.1, subject to the reported limit. Combinations require 1.2,
shortcut support, and the reported keys and modifiers. The base
`protocolVersion` may still be `1.0`: the app checks the extension version
and capabilities. The drawer's `?` button shows the current dongle's support.

The app automatically splits input into sequentially acknowledged requests:
at most 20 key presses per chunk, additionally constrained by action count,
text field, serialized message size, and BLE MTU. The current firmware
limits the field to 256 bytes and a sequence to 32 actions, but smaller
device or connection limits take precedence. In this drawer each request
must fit in a single BLE write; protocol fragmentation does not increase
that limit. A combination is not split, DELAY is a separate chunk, and
chunk boundaries do not add ENTER. The next chunk is sent only after the
previous one is confirmed complete. The slider offers 5–50 ms in 5 ms
steps, but firmware rejects 5 ms: effectively 10–50 ms, default 10 ms.

### Copy-ready examples

Copy the example content without an extra final newline unless an extra
ENTER is intended. Marker examples require `{ }` enabled and a compatible
dongle. Focus the indicated target before sending.

**Plain text**, focus a text field:

`Hello, world!`

**Multiline text**, focus an editor — ENTER only between lines:

`First line{{@SRT:ENTER}}Second line{{@SRT:ENTER}}Third line`

**Combinations**, focus an editor (select all, copy, then switch):

`{{@SRT:CTRL+A}}{{@SRT:CTRL+C}}{{@SRT:ALT+TAB}}`

**Windows Notepad** — desktop available, Run dialog not already open:

`{{@SRT:WIN+R}}{{@SRT:DELAY:1000}}notepad{{@SRT:ENTER}}{{@SRT:DELAY:1500}}Hello from PassMgr`

**PowerShell**, focus a ready console:

`Write-Output 'Hello from PassMgr'{{@SRT:ENTER}}{{@SRT:DELAY:500}}Get-Date{{@SRT:ENTER}}`

**Bash**, focus a ready terminal:

`printf 'Hello from PassMgr\n'{{@SRT:ENTER}}{{@SRT:DELAY:500}}pwd{{@SRT:ENTER}}`

**Text, shortcuts, and delays**, focus an editor:

`First{{@SRT:ENTER}}{{@SRT:DELAY:500}}Second{{@SRT:CTRL+A}}{{@SRT:CTRL+C}}`

Startup time varies by computer; increase DELAY up to 5000 ms if necessary.
Macros act in the focused window: review them before sending.

### Instructions for LLMs

Generate only content to paste into PassMgr **Send text**, without Markdown
fences or explanations in the output. Use printable ASCII, Polish letters,
CR/LF and TAB; Polish letters are automatically mapped using `RALT` even
when interpretation is disabled, so the dongle must report `RALT` support.
The target uses a US-compatible HID layout and, for Polish letters, a layout
such as Polish programmers'. With interpretation enabled, use
`{{@SRT:NAME}}`, `{{@SRT:MODIFIER+KEY}}`, or
`{{@SRT:DELAY:milliseconds}}`. Names are case-insensitive; spaces around
`+` are allowed. Keys: `A`–`Z`, `0`–`9`, `F1`–`F12`, `ENTER`, `TAB`, `ESC`,
`BACKSPACE`, `SPACE`, `DELETE`, `INSERT`, `HOME`, `END`, `PAGE_UP`/`PAGEUP`,
`PAGE_DOWN`/`PAGEDOWN`, `ARROW_UP`/`UP`, `ARROW_DOWN`/`DOWN`,
`ARROW_LEFT`/`LEFT`, `ARROW_RIGHT`/`RIGHT`, `WIN`. Modifiers are `CTRL`,
`ALT`, `SHIFT`, `WIN`, `RALT`: use one to four distinct modifiers followed by
one key. DELAY accepts digits `1`–`5000` ms with no space after the colon.
Do not use legacy `{{ENTER}}` or backslash escaping; a literal `{{@SRT:`
prefix requires interpretation to be disabled. Every actual line break or
TAB executes ENTER or TAB: do not add one accidentally, especially at the
end. Shortcuts require a 1.2 dongle with the relevant capabilities; DELAY
requires at least 1.1. The user should review the result and set focus before
sending.
