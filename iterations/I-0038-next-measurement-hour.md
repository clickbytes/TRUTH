# I-0038 — godzinny sprint „Następny pomiar”

Okno pracy 2026-12-10 23:56–2026-12-11 00:56 UTC. Punkt startowy repozytorium `b5d58d7`. Z katalogu 100 obiektów wybraliśmy jeden audytowalny przykład, żeby ustalić, która dodatkowa informacja może oddzielić sygnał planety od zakłócenia pomiaru lub gwiazdy. Nie jest to ranking zamieszkiwalności.

```text
Katalog 100 obiektów
├─ Metadane piątki → rozróżnij wiersz produktu, redukcję i wizytę
│  └─ TRAPPIST-1 e → cztery wizyty → obserwacyjny audyt powtarzalności
├─ Równe zasoby → dwa warianty analizy → oba okna tej samej ekspozycji
│  └─ Brak rozstrzygnięcia → kandydat na pomiar referencyjny e/b
├─ Kontrole → sześcian 1 ly (syntetyczny) + Ziemia/Tytan (metadane)
└─ Reguła kolejki → próba adaptacji i powrotu → bez zmiany polityki
```

## Co udało się rozdzielić

| Zapis | Rodzaj dowodu | Wynik i ograniczenie |
|---|---|---|
| [I-0028](I-0028-product-metadata.md) | Zamrożone metadane | 26 wierszy produktów dla pięciu obiektów, nie 26 niezależnych wizyt. LHS 1140 b pozostaje w katalogu wyłącznie jako metadane, bez oceniania i przekazania wyniku do analizy. Agent metadanych odnotował podgląd tekstu przed właściwą tabelą; nie otwierał produktu, nie transkrybował podglądu i nie użył go w decyzji. Nie deklarujemy bezwzględnego zaślepienia całego zespołu. |
| [I-0032](I-0032.md) | Natywne metadane MAST | 52 odpowiedzi dały cztery obserwacje TRAPPIST-1 e (1331), trzy LTT 1445 A b (2708), dwie GJ 486 b (1743) i niepotwierdzone powiązanie eps Ind (inny filtr). Wartości ekspozycji i różnice końców MJD pozostają osobne. Zera w zapytaniu po nazwie nie oznaczają braku danych. |
| [I-0033](I-0033.md) | Obserwacje archiwalne | Dwie rozłączne pary z czterech wizyt TRAPPIST-1 e dały χ² = 6,142 przy 8 stopniach swobody, p = 0,631 dla zadanego odniesienia diagonalnego. Brak odrzucenia nie jest pomiarem zerowej kowariancji. |
| [I-0030](I-0030.md), [I-0035](I-0035.md) | Symulacja na rzeczywistych siatkach wizyt | W dziewięciu scenariuszach analiza tylko 2,20–2,50 µm miała SD o 0,76–1,68 ppm większe niż analiza tylko 3,15–3,55 µm. Pokrycie 96,66–100% nie spełniało celu 93–97% we wszystkich przypadkach. Obie analizy to ograniczenia tej samej ekspozycji PRISM, nie dwa harmonogramy JWST. Użycie obu okien poprawiło modelowe SD o 0,0016–1,20 ppm względem lepszego wariantu jednopasmowego i nie spełniło kryterium ≥1 ppm we wszystkich scenariuszach. |
| [I-0036](I-0036.md) | Warunkowa analiza proxy gwiazdy | W centralnym przypadku modelu bliski czasowo pomiar b wygrywa z niezależnym powtórzeniem e powyżej korelacji ≈0,786. Przy korelacji 0,8 i błędzie dopasowania 0,5 jednostki szumu zysk maleje do ok. 1,09 ppm. To próg do skonfrontowania z danymi, nie pomiar korelacji ani prognoza kosztu JWST. |
| [I-0037](I-0037.md) | Eksploracyjny audyt metadanych e/b | MAST wskazuje publiczne ścieżki CAOM dla obserwacji 1, 3 i 15 programu 6456. STScI raportuje 6 archiwalnych wizyt dla 6456 i 8 dla 9256 oraz jedną wycofaną w 9256. Wyszukiwanie 9256 i listowanie produktów nie odpowiedziały w czasie, nie ma porównywalnego kosztu. Przekroczono limit czasu protokołu, więc to wskazówka do odtworzenia, a nie zaliczony test. |
| [I-0029](I-0029-solar-cube.md) | Syntetyczny sześcian 1 ly wokół Słońca | Zmiana samej absorpcji tła przesunęła strumień H I 21 cm z 0,19604 do 0,02707. Cztery inne kanały się nie zmieniły. Idealny niezależny pomiar głębokości optycznej odtwarzał strumień wejściowy z błędem poniżej 1e-12. Żaden pomiar nie waliduje rozkładu 3D tego sześcianu. |
| [I-0034](I-0034.md) | Metadane geometrii | Ziemia EPOXI HRII, faza 57,521°, oświetlona frakcja 0,7685, średnica 96,55″. Brak nakładania z porównawczym filtrem tranzytowym HAT-P-4. Dla surowego VIMS Tytana nakładanie obwiedni 0,0658 µm, bez zakresu wysokości stycznej wybranego promienia. Nie są to widma walidacyjne w równoważnej geometrii. |
| [I-0031](I-0031.md) | Syntetyczny wybór obserwacji | Test na 1024 sparowanych ziarnach. Monitorowanie zmiany odzyskało 11,06 pkt proc. względem uczonej polityki bez zabezpieczenia, ale strata 2,27 pkt proc. względem wspólnego odniesienia nadal przekraczała próg 2 pkt proc. Katalog zachowuje jawną regułę, bez RL. |

## Co to zmienia w badaniu ewolucji materii

Kontrola 1 ly pokazuje, że zmiana widma nie musi oznaczać przemiany materii wewnątrz regionu. Nawet przy nieruchomym źródle zmienia ją materiał na linii widzenia. W osobnym teście [I-0026](I-0026.md) zmiana składu wnętrza mogła oznaczać reakcję albo napływ materii, a niezależna obserwacja strumienia rozdzielała zadane warianty. Przy empirycznej iteracji trzeba zachować trzy rozłączne pola w rekordzie regionu: hipoteza przemiany, wymiana przez granicę, oraz efekt operatora obserwacji. Same podobieństwa widmowe nie datują materii ani nie potwierdzają wspólnej historii. Skalę 1 ly traktować jako jednostkę obliczeń, nie jako domyślną rozdzielczość danych.

## Odtworzenie i kontrola zakresu

Sprawdzenia niezależne, wersje, założenia, korekty i zachowane niepowodzenia są w podlinkowanych iteracjach. Chronologia poprawek P-0030 obejmuje jeden lokalny zapis protokołu, przy którym kontrolę tożsamości wywołano niepoprawnie i sprawdzono bezpośrednio potem. Korekta skrótu CRLF/LF w P-0035 została zapisana przed przeliczeniem wyników. W szczególności osobne przeliczenie odtwarza wszystkie 18 porównań jednopasmowych i 288 zestawień proxy, a trzy warianty karty oraz dziewięć scenariuszy generują się z dwóch zamrożonych manifestów. Pokrycie przedziału w symulacji nie rozstrzyga o błędach w nowych danych. Obecny koszt opcji oznacza jeden przyjęty ekwiwalent tej samej wizyty PRISM, nie liczbę godzin wraz z narzutem. Powtórne uruchomienie na zamrożonych wejściach potwierdziło identyczne dane JSON P-0030 i P-0029, identyczny skrót całego raportu P-0035 oraz niezależne sprawdzenia P-0031, P-0033 i P-0036. Pierwsze lokalne uruchomienie P-0033, P-0035 i P-0036 na głównym drzewie wykazało brak plików wejściowych; powtórzenie z czterema odzyskanymi i sprawdzonymi plikami P-0020 powiodło się. Pierwsze proste przekierowanie stdout P-0029 dodało do JSON ostrzeżenia kompilatora; oddzielenie diagnostyki dało zgodny wynik. P-0032 odtworzono z 52 buforowanych odpowiedzi. Niezależny przegląd potwierdził skróty opublikowanego katalogu i jego wejść oraz powiązanie wszystkich ośmiu wymienionych produktów L3 z odpowiednim rodzicem. P-0034 sprawdzono na wszystkich dziewięciu dostępnych lokalnie skrótach odpowiedzi. C#/.NET obsługuje obliczenia bazowe i aplikację, Python stanowi niezależną ścieżkę weryfikacji; nie zgłaszamy zysku GPU.

Karta działa w lokalnym katalogu rewizji 1. Test HTTP potwierdził 100 obiektów, jedną kartę TRAPPIST-1 e z trzema opcjami, dziewięcioma scenariuszami i statusem `unresolved`, brak zwycięzcy i brak karty dla LHS 1140 b. Sprawdzono HTML i logikę klienta w Node na minimalnym zastępniku DOM, z rzeczywistym połączeniem HTTP. Test objął bezpośredni link i przełączenie na obiekt odłożony. Nie przeprowadzono kontroli wyglądu w przeglądarce. Niezależny przegląd potwierdził zgodność skrótu karty z artefaktem oraz odtworzył ułamek oświetlonej tarczy z podanej fazy, średnicę kątową oraz nakładanie zakresów Ziemi i Tytana z filtrem tranzytowym.

Polecenie uruchomienia wersji z kartą dla nowej bazy albo istniejącej bazy utworzonej z tego samego seeda:

```powershell
dotnet run -c Release --project src/Truth.Catalogue -- --seed sources/world-catalogue/seed.json --db runs/catalogue-local/catalogue.db --world-cells results/P-0024-world-cells.json --coverage-registry results/world-catalogue-coverage/coverage-registry.json --measurement-cards results/next-measurement-cards.json
```

## Decyzja i następny minimalny test

Zachować oba okna już rejestrowane przez PRISM, a kartę TRAPPIST-1 e zostawić jako nierozstrzygniętą. Nie wnioskować o składzie atmosfery, biosygnaturze ani zmienności Słońca. Przed otwarciem wyników e/b oddzielnie zarejestrować: definicję bliskości czasowej, maski pasm i kontrolę offsetów, metrykę korelacji i błędu niedopasowania, niezależną jednostkę podziału, referencję e+e, weryfikację empirycznego pokrycia i porównywalny koszt. Następnie sprawdzić, czy przedział na korzyść proxy wyklucza zero i czy wynik przechodzi test po zmianie redukcji. Jeżeli liczba niezależnych par jest za mała, wynik pozostaje nierozstrzygnięty. Na ścieżce lokalnego sześcianu następnym testem jest ograniczenie niepewności głębokości optycznej niezależnym obserwablem, bez używania całej kolumny H I jako mapy gęstości 1 ly.

Roboczy kontrakt następnego protokołu, do zamrożenia przed odczytem amplitud:

1. Ustalić z dokumentacji i metadanych, czy jedna obserwacja zawiera obydwa tranzyty. Nie utożsamiać numerycznego ID MAST z numerem tranzytu. Zapisać czasy osobnych zdarzeń, kolejność i wspólną linię bazową. Dwie redukcje tej samej ekspozycji stanowią test wrażliwości, nie dwie pary.
2. Dla każdej dopuszczonej pary użyć wcześniej zamrożonych okien PRISM, maski i operacji normalizacji. Wynik główny to sparowana różnica błędu prognozy lub odzyskania amplitudy dla e+b i e+e przy tym samym czasie teleskopu i takiej samej definicji niepowodzenia. Zakres wnioskowania oszacować na pełnych wizytach, nie na pikselach lub pojedynczych binach spektroskopowych.
3. Nie dopasowywać korekcji do tej samej pary, na której ogłasza się przewagę. Po rozdzieleniu wizyt lub kampanii ocenić skorelowanie pozostałości, błąd niedopasowania, pokrycie i stabilność względem drugiej redukcji. Porównanie z progiem 0,786 ma sens tylko dla warunków modelu P-0036, nie jako uniwersalny warunek dla realnych wizyt.
4. Najpierw potwierdzić dostępność porównywalnego e+e i liczebność par. Jeśli brakuje któregoś składnika, opublikować audyt samych metadanych lub eksploracyjną estymację bez werdyktu o przewadze. Koszt dolicza wszystkie ekspozycje, czas poza tranzytem, przerwy i kalibrację, a brakujące składniki pozostają jawne.

[Rejestr ustaleń](../FINDING.MD)
