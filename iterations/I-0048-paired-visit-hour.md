# I-0048 — Druga godzina iteracji. Od metadanych JWST do sprawdzalnej osi czasu

Okno pracy rozpoczęło się 2026-12-11 o 01:03:38 UTC. Repozytorium startowało z `294a007f1ebcc0bed349163795b5ee65643cc18c`. Punktem wyjścia była nierozstrzygnięta karta TRAPPIST-1 e z [pierwszej iteracji](I-0038-next-measurement-hour.md). Pytanie pozostało takie samo: czy obserwacja b daje lepszą referencję gwiazdową niż powtórzenie e przy porównywalnym koszcie?

```text
TRAPPIST-1 e · nierozstrzygnięte
├─ Czy są publiczne dane i porównywalny koszt?
│  └─ 8 grup 9256 → 6/14 kandydatów w oknie kosztu APT
├─ Czy zegar i geometria czasowa dopuszczają oba tranzyty?
│  ├─ 18 natywnych zegarów → 11/14 mieści prognozowane okna
│  ├─ koszt ∩ czas → 5 kandydatów do walidacji
│  └─ 3 pliki → INT_TIMES bez widm → regularne przerwy, bramka 95% niezaliczona
├─ Czy istnieje niezależny i bliski czasowo wariant e+e?
│  ├─ 8 dodatkowych grup sprawdzonych po numerze wizyty → 0 dopuszczonych
│  └─ 4 dawne wizyty → do najbliższej pełnej pary ~348 dni → najwyżej 2 rozłączne bloki
├─ Jak łatwo pomylić zysk z kalibracją?
│  └─ moc i test ciągły → zależna referencja może dać fałszywą pewność
└─ Katalog 100 obiektów → archiwum osobno od symulacji → bez zmiany werdyktu
```

| Zapis | Rodzaj dowodu | Wynik i granica |
| --- | --- | --- |
| [I-0039](I-0039.md) | Natywne metadane | Osiem publicznych grup L3 programu 9256. Sześć z 14 kandydatów mieści się w ±10% wobec 11,30 h rozliczanych przez APT za dwie odrębne wizyty 1331. W tych ośmiu grupach wartość CAOM t_exptime odpowiada natywnemu EFFEXPTM NRS1 pomnożonemu przez liczbę segmentów; to nie jednostka kosztu. |
| [I-0040](I-0040.md) | Syntetyczne planowanie | Dwa niezależne bloki nie mogą osiągnąć jednostronnego progu p=0,05 dla dokładnego testu znaków. W centralnym przypadku dokładna moc tego testu przy 768 blokach wyniosła 36,77%, nie 80%. Liczby bloków nie są planem zakupu czasu JWST. |
| [I-0041](I-0041.md), [I-0043](I-0043.md) | Metadane i plany obserwacji | Po sprawdzeniu wszystkich ośmiu dodatkowych grup ujawnionych przez zarejestrowane filtry nie dopuszczono żadnej nowej wizyty wyłącznie e. Plany innych planet lub mieszane nie tworzą niezależnej kontroli. To zakres jednego zamrożonego wyszukiwania. |
| [I-0042](I-0042.md) | Barycentryczne metadane i prognoza | 11 z 14 kandydatów e/b z marginesem 60 minut; 13 przy 30 min i zero przy 90 min. Pięć wspólnych trafień filtrów kosztu i czasu. Prognozowane okno nie jest mierzonym tranzytem. |
| [I-0044](I-0044.md) | Syntetyczny test odporności | Test ciągły poprawił moc centralnego modelu przy 768 blokach z 38,7% do 68,0%, poniżej progu 80%. W stresie ze wspólnym szumem walidatora odrzucił hipotezę zerową w 2048/2048 prób mimo jednakowego prawdziwego błędu MSE. Wniosek dotyczy modelu z przeciekiem, nie atmosfery. |
| [I-0045](I-0045.md) | Metadane znaczników czasu z rzeczywistych plików | Trzy tabele INT_TIMES, 54 897 kolejnych znaczników integracji, bez pobierania widm. Wszystkie pięć okien około 83,33% pokrycia czasowego, mimo że maksymalna przerwa wynosi około 0,230 s. Próg 95% pozostaje niespełniony. |
| [I-0046](I-0046.md) | Deterministyczna kontrola epok | Najmniejsza odległość między pojedynczą wizytą e a kandydatem wynosi 250,23 dnia, a do najbliższej pełnej pary potrzeba promienia 347,82 dnia. Promień 180 dni daje zero porównań, 365 dni jedno, 730 dni dwa. To czułość na zakres kalendarza, nie pomiar stabilności gwiazdy. |
| [I-0047](I-0047.md) | Diagnostyka kadencji na tych samych znacznikach | Proporcja 5/6 jest zgodna we wszystkich sześciu przekrojach. Żaden bezwzględny model nie przechodzi 2 ms. Rejestrowany krok jest około 20,7 ms dłuższy od nominalnego, bez potwierdzonej przyczyny. Nie zmieniamy progu P-0045. |

## Co zmieniło się w decyzji

Nie ma podstaw do rekomendacji nowego harmonogramu ani przewagi b jako referencji. Zostawiamy oba okna przy redukcji PRISM, nie traktując ich jako osobnych wizyt. Pięć wskazówek do pomiaru to 6456-001/015 i 9256-009/010/013. Warto planować na poziomie pełnej wizyty, z natywną skalą czasu, uwzględnieniem czasu rozliczanego, niepowtarzaniem etapów redukcji i niezależnym źródłem walidacji.

Kolejny minimalny test nie zaczyna się od czytania głębokości. Najpierw należy wskazać porównywalną wizytę e-only o bliskiej epoce i niezależnej kalibracji oraz zarejestrować weryfikację rzeczywistych kontaktów i jakości integracji pięciu wizyt. Dla kontroli pokrycia osobno raportować regularną kadencję, nieoczekiwane luki i maskę jakości. Jeżeli nie ma wystarczających par, raportować wyłącznie wykonalność lub eksploracyjną kowariancję, bez zmiany karty.

## Odtworzenie i artefakty

Katalog uruchomiony na istniejącej rewizji, z dokładnie 100 obiektami. Karta TRAPPIST‑1 e zachowuje trzy opcje, dziewięć scenariuszy i brak zwycięzcy. Nowe panele metadanych archiwalnych i mocy syntetycznej są osobne, nie są opcjami o koszcie modelowym. Testy HTTP obejmują wersję rozszerzoną, wersję tylko z metadanymi, plik starszego formatu i brak pliku. Odłożony LHS 1140 b zachowuje pustą kartę, nie był przedmiotem żadnego nowego zapytania. Graficznego testu na rzeczywistej przeglądarce nie wykonano, ponieważ środowisko nie wystawiło dostępnego okna. Logika renderowania została zweryfikowana na zastępczym DOM.

Każde ustalenie i każdy wynik negatywny są opisane w [FINDING.MD](../FINDING.MD). Zakres i kryteria falsyfikacji są w [rejestrze twierdzeń](../claims/paired-visit-readiness.md). Linkowane iteracje zawierają protokół, odbiory archiwalne, wersje, skróty danych i polecenia. Oryginalne odpowiedzi pozostają lokalne. Niezależne weryfikatory publicznych rekordów nie udają dostępu do tych plików; surowe odtworzenia i porównanie skrótów przeprowadzono oddzielnie. Kod obliczeń mocy jest w C#/.NET, niezależne wzory i kontrola metadanych w Pythonie. Nie deklarujemy przyspieszenia GPU.
