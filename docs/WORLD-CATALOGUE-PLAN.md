# Katalog 100 pobliskich światów — plan aplikacji i iteracji

Status: propozycja implementacji dla ścieżki H. Pierwsze pytanie brzmi, dla których światów dostępne pomiary pozwalają odróżnić widmo zawierające sygnał metanu od widma odniesienia przy ustalonym budżecie obserwacji. Ocena gotowości do tego testu dotyczy konkretnego obiektu, produktu i pytania. Pochodzenie gazu wymaga oddzielnego protokołu.

## Przebieg pracy

```text
Źródła i archiwa → rejestr obiektów, aliasów i produktów → pula rezerwowa
                             ↓
              reguła początkowa → wersja 1 z setką obiektów
                             ↓
             katalog w przeglądarce + interfejs JSON dla agentów
                             ↓
       nowe źródło / korekta / nowy cel → propozycja ze wskazaniem różnic
                             ↓
        niezależna weryfikacja → decyzja koordynatora → kolejna wersja
                             ↓
        zamrożony wybór do badania → wynik z niepewnością → zapis iteracji
```

### 1. Skąd bierze się pierwsza setka

- Proponowany skład to sześć obiektów Układu Słonecznego (Ziemia, Wenus, Mars, Tytan, Europa i Enceladus), dwa uprzednio wybrane cele spektroskopowe (TRAPPIST-1 e i LHS 1140 b) i 92 najbliższe pozostałe potwierdzone egzoplanety o dostępnej dodatniej odległości do układu. Sortowanie po odległości w pc i trwałym identyfikatorze rozstrzyga remisy. Zachowujemy datę, wersję zapytania, jednostkę, niepewność i listę wyłączeń. Dla ciał Układu Słonecznego podajemy gospodarza i geometrię konkretnego pomiaru.
- Obiekty lokalne służą różnym pytaniom. Ziemia dostarcza odniesienia, Tytan sprawdza interpretację metanu, a Enceladus ma osobną kolejkę dla pomiarów pióropusza. Rozróżniamy pomiary atmosferyczne, in situ i materiał powierzchniowy. Porównujemy obserwacje o zgodnej geometrii albo jawnie modelujemy różnice.
- Źródła startowe to [NASA Exoplanet Archive](https://exoplanetarchive.ipac.caltech.edu/), [MAST](https://mast.stsci.edu/) i [NASA Planetary Data System](https://pds.nasa.gov/). Katalog potwierdza tożsamość obiektu. Do pomiaru potrzebujemy identyfikatora konkretnego produktu, wersji redukcji, jednostek i dokumentacji instrumentu. Adapter zapisuje zapytanie, datę, reguły użycia, rozmiar i SHA-256 pobranego pliku. Odświeżenie tworzy nową rewizję źródła. Awaria archiwum zachowuje ostatni udany odczyt i datę nieudanej próby.
- Przed pierwszą publikacją ekran pokazuje stan importu. Publikacja następuje jednym zapisem po uzgodnieniu 100 odrębnych identyfikatorów. Kandydatów ponad stan można swobodnie gromadzić w rezerwie. Obiekt opuszczający setkę zachowuje historię i może wrócić.

### 2. Jak kandydat trafia do kolejki analiz

1. **Identyfikacja.** Dla obiektu przechowujemy typ, gospodarza, aliasy, odległość z niepewnością i źródło. Każdy produkt wskazuje obiekt, instrument, wizytę, zakres, rozdzielczość, kalibrację, maski jakości, niepewności i pokrewne redukcje.
2. **Stan wiedzy.** Pole liczbowe ma jednostkę i kategorię: pomiar, granica, wielkość wyprowadzona, model albo brak z przyczyną. Dwie redukcje tej samej ekspozycji mają wspólny identyfikator pochodzenia. Obserwacja metanu, prognoza czułości i hipoteza o źródle gazu dostają osobne pola.
3. **Reguła do weryfikacji w pierwszym protokole.** Dostępny produkt obejmujący wybrane pasmo z udokumentowaną niepewnością kwalifikuje się do testu czułości. Pierwszeństwo przy porównywalnym koszcie ma obserwacja z kalibracją i niezależnym powtórzeniem. Brak danych, ograniczenie czułości i błąd pobierania mają osobne statusy. Kolejność rozstrzygamy w obrębie jednego pytania i rodzaju pomiaru. Interfejs wyświetla powód i brak, który mógłby zmienić decyzję.
4. **Zmiana składu.** Agent może proponować przesunięcie w kolejce lub wymianę obiektu. Propozycja wymiany wskazuje jednocześnie obiekt wychodzący, wchodzący, źródło, regułę, koszt następnego testu i wpływ na role kontrolne. Koordynator zapisuje decyzję. Nowa publikacja, korekta aliasu lub nowy pomiar może ponownie otworzyć sprawę. Poprzedni ranking pozostaje dostępny do odtworzenia.

### 3. Aplikacja dla człowieka i agentów

- **C# / .NET 10.** Proponowany wariant lokalny to ASP.NET Core z Razor Pages, HTTP/JSON i SQLite. Widok i agenci wywołują te same operacje domenowe. Numery rewizji, transakcje i ograniczenia unikalności obsługują współbieżną pracę. Duże pliki naukowe trafiają do pamięci podręcznej poza Git, a ich manifesty do repozytorium.
- **Ekrany.** Katalog i rezerwa z filtrami typu świata, pytania, instrumentu, pasma i braków. Karta obiektu z obserwacjami, cytowaniami i historią. Porównanie dwóch obiektów obok siebie. Kolejka zadań i panel zatwierdzania ze zmianą „przed/po”. Każdy widok podaje wersję katalogu, datę danych i przyczynę miejsca w kolejce.
- **Interfejs agenta.** Odczyt katalogu i źródeł, pobranie zadania na czasową dzierżawę, przesłanie dowodu, zgłoszenie poprawki lub wymiany, sprawdzenie decyzji. Operacja zapisu zawiera identyfikator żądania, wykonawcę i oczekiwaną rewizję. Ponowienie tej samej operacji zwraca poprzedni wynik. Konflikt rewizji zwraca bieżącą wersję do ponownego porównania. Po wygaśnięciu dzierżawy zadanie może przejąć inny agent.
- **Trwałość.** Zatwierdzenie wymiany aktualizuje skład, numer rewizji i dziennik w jednej transakcji. Wycofanie pomyłki dodaje decyzję odwracającą. Eksport każdej opublikowanej wersji obejmuje 100 obiektów, identyfikatory źródeł, politykę wyboru i sumę kontrolną. Publikacja wersji katalogu i scalenie kodu aplikacji mają osobne historie.

### 4. Podział odpowiedzialności

Przykładowy przebieg dla agenta to `GET /catalogue`, `POST /tasks/claim`, `POST /proposals`, a dla koordynatora `POST /proposals/{id}/decision`. Wersję historyczną udostępnia `GET /catalogue/revisions/{id}`. Panel i CLI mogą uruchamiać odświeżenie na żądanie. Po pobraniu poprawki adapter wylicza różnicę względem ostatniego manifestu i przekazuje ją do recenzji. Historia pokazuje też odrzucone propozycje oraz ich uzasadnienia.

| Rola | Zadanie | Odbierany wynik |
|---|---|---|
| Koordynator | Ustala jedno pytanie iteracji, przydziela zadania, rozstrzyga sprzeczności, zatwierdza wymiany, recenzuje i scala PR | Decyzja, opublikowana rewizja, podsumowanie i następne pytanie |
| Luna — źródła | Adaptery archiwów, identyfikacja i deduplikacja, warunki użycia, zamrożone manifesty | Powtarzalny import, jawne braki i błędy |
| Luna — aplikacja | Model danych, API, widoki, transakcje, wznowienie pracy po awarii | Działająca lokalna aplikacja i testy ścieżek użytkownika oraz agenta |
| Luna — nauka | Definicja pasma, model odniesienia, koszty, selekcja, symulacje i ocena wykrywalności | Protokół, wyniki z niepewnością, przypadki nierozstrzygnięte |
| Luna — niezależna kontrola | Odtwarza import, bada konflikty i awarie, sprawdza pochodzenie i podział próby | Recenzja ze wskazaniem konkretnych rozbieżności |

Role można uruchamiać falami. Recenzent sprawdza pracę innego wykonawcy. Domyślna obsada to agenci Luna z poziomem rozumowania high. Koordynator ogranicza równoległość do dostępnych miejsc i wydziela maszynę na czas benchmarków.

### 5. Kolejność PR-ów i kryteria odbioru

| Etap | Dostawa | Warunek odbioru |
|---|---|---|
| 1. Reguły i źródła | Pytanie, słownik danych, polityka wyboru, definicja odległości, źródła i przykładowy manifest | Dwóch wykonawców jednakowo klasyfikuje alias, brak pomiaru, górną granicę i dwie redukcje jednej obserwacji. Protokół i podział zatwierdzone przed oceną wyników. |
| 2. Katalog lokalny | Import, SQLite, eksport, minimalne API i widok listy | Pierwsza rewizja zawiera dokładnie 100 różnych obiektów. Odtworzenie z zamrożonych źródeł daje ten sam skład i skrót kanonicznego eksportu. |
| 3. Obsługa zmian | Rezerwa, porównanie, propozycje, dzierżawy, historia i przywracanie | Dwóch agentów proponuje wymianę tego samego obiektu. Jedna decyzja wygrywa, druga otrzymuje konflikt. Awaria podczas zapisu i ponowienie pozostawiają dokładnie 100 obiektów i spójny dziennik. |
| 4. Przesiew całej setki | Kolejka według pytania i wykaz braków | Każdy wpis ma produkt źródłowy albo udokumentowany brak i następny krok. Inny agent odtwarza kolejność z tej samej wersji polityki i katalogu. |
| 5. Pilotaż naukowy | Ziemia, Tytan i TRAPPIST-1 e jako pierwszy przebieg. LHS 1140 b odłożona do sprawdzenia przenoszalności | Z góry ustalone pasmo, budżet, miary błędów, wstrzyknięcia syntetyczne, czułość i reguła abstencji. Wynik może być górną granicą albo brakiem rozróżnialności. |
| 6. Opcjonalny CUDA | Ten sam zamrożony zestaw atmosfer i szumów na CPU i GPU | Porównanie czasu od wejścia do wyniku, pamięci, błędu liczbowego i zgodności decyzji dla kilku rozmiarów partii. Wynik określa, od jakiej wielkości pracy używać GPU. |

Podział walidacyjny stosujemy na poziomie układu gwiazdowego i wspólnego pochodzenia danych. Publicznie znane wyniki LHS 1140 b ograniczają stopień zaślepienia. Przed sprawdzeniem przenoszalności zapisujemy wersję procedury i konkretne odłożone wizyty. Po obejrzeniu wyników zmiana reguły otwiera nową iterację. Punktem odniesienia dla wydajności będzie pomiar na nowym zadaniu. [Dotychczasowe doświadczenie z CPU i GPU](../decisions/D-0002.md)

W etapie 5 porównujemy widmo z sygnałem i bez sygnału CH₄, zmieniając dozwolony skład tła, temperaturę, chmury, zanieczyszczenie widmem gwiazdy i szum instrumentu. Rejestrujemy odsetek fałszywych alarmów i czułość przy tej samej ekspozycji. Archiwalne pomiary, sztuczne wstrzyknięcia i prognozy wykrywalności mają odrębne oznaczenia. Warto sprawdzić istniejące mechanizmy [deterministycznego wykonania i wznowienia](../src/Truth.Cli/README.md). Identyfikator świata, scenariusza i powtórzenia wyznacza ziarno niezależnie od kolejności zadań. Ponowienie po przerwaniu ma odtworzyć wynik.

### 6. Dokumentacja i rytm pracy

1. **Początek iteracji.** Koordynator zapisuje pytanie w `questions/` i odpowiedni protokół w `protocols/`. Dla badania rejestruje jednostki, zakresy, punkt odniesienia, budżet, ziarna, podział, regułę decyzji i sposób liczenia niepewności. Dla zmiany aplikacji opisuje scenariusz użytkownika i test odbioru.
2. **Realizacja.** Zadanie zawiera właściciela, wejścia i identyfikator wersji. Agent pracuje na krótkiej gałęzi. Manifesty i prawa do danych zapisuje w `sources/`, polecenia i środowisko przy wynikach, a nieudane pobrania lub pomiary w tym samym rejestrze co udane próby.
3. **Odbiór.** Drugi agent powtarza kluczowy test z manifestu. CI na Windows i Linux sprawdza lokalny import i eksport bez sieci, migrację schematu, operacje przez API i widok oraz odtworzenie przykładowej wersji. Dostępność żywego archiwum ma osobny test z datą.
4. **Scalenie.** Po sprawdzeniu tożsamości repozytorium koordynator weryfikuje zakres PR i zielone testy dla recenzowanego commita, scala, usuwa gałąź i sprawdza stan `main`. Dla zmiany polityki dokumentuje skutki dla składu katalogu przed publikacją nowej wersji.
5. **Raport.** W `iterations/` zapisujemy działające elementy, błędy, luki i następny test. `results/` przechowuje manifest wyjściowy i niepewności, `decisions/` zmiany reguł, a `claims/` twierdzenia wraz z zakresem i warunkiem obalenia. Raport katalogu podaje konkretne liczniki, np. „produkty ze zweryfikowanym zakresem i niepewnością / 100”, oraz koszty czasu, pobierania i obliczeń.
