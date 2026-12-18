# Budowanie aplikacji Android

- Przed budowaniem korzystaj z istniejącej konfiguracji środowiska i pozwól
  mechanizmowi .NET standardowo wykryć Android SDK oraz JDK. Nie ustawiaj
  ręcznie ścieżek, jeśli wykrywanie działa.
- Jeśli JDK nie zostanie wykryte, sprawdź kolejno:
  1. katalog wskazywany przez `JAVA_HOME`;
  2. lokalizację `javac.exe` dostępną przez `PATH` i katalog nadrzędny JDK;
  3. `C:\Program Files\Android\Android Studio\jbr`;
  4. katalogi `C:\Program Files\Microsoft\jdk-*`;
  5. katalogi `C:\Program Files\Eclipse Adoptium\jdk-*`;
  6. katalogi `C:\Program Files\Java\jdk-*`.
- Dla każdej znalezionej instalacji zweryfikuj obecność `java.exe` i
  `javac.exe`, a następnie wersję JDK. Musi być zgodna z wymaganiami projektu
  (obecnie JDK 21); przed zmianą wymaganej wersji sprawdź konfigurację i
  dokumentację projektu.
- Jeśli standardowe wykrywanie JDK przez .NET nie zadziała, przekaż wybraną,
  zweryfikowaną ścieżkę do katalogu JDK przez
  `-p:JavaSdkDirectory="<ścieżka-do-JDK>"`.
- Android SDK wykrywaj najpierw przez istniejącą konfigurację i standardowy
  mechanizm .NET. Jeśli wykrywanie nie zadziała, sprawdź kolejno `ANDROID_HOME`,
  `ANDROID_SDK_ROOT` oraz `%LOCALAPPDATA%\Android\Sdk`. Zweryfikuj, że wskazany
  katalog zawiera wymaganą instalację SDK. Ustaw
  `-p:AndroidSdkDirectory="<ścieżka-do-SDK>"` tylko wtedy, gdy automatyczne
  wykrywanie zawiedzie.
- Nie zapisuj bezwzględnych ścieżek JDK ani Android SDK charakterystycznych
  dla jednego komputera w plikach projektu. Przy dwóch stanowiskach korzystaj
  z lokalnych zmiennych środowiskowych lub parametrów przekazywanych przy
  budowaniu.
- Nie instaluj ponownie JDK, Android SDK ani workloadów .NET bez uprzedniego
  sprawdzenia istniejących instalacji i uzyskania zgody użytkownika.
