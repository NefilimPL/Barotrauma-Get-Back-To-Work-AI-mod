# Barotrauma Smarter-er AI

Pakiet lokalny dla Barotraumy 1.15.34.1 i wtyczki LuaCsForBarotrauma 1.0.121.

## Instalacja

1. Skopiuj folder `Barotrauma Smarter-er AI` do folderu `LocalMods` instalacji Barotraumy. Kopia powinna zawierać `filelist.xml` bezpośrednio w głównym folderze pakietu.
2. Włącz wtyczkę **LuaCsForBarotrauma** i zezwól w ustawieniach LuaCs na uruchamianie C#. Włącz **Barotrauma Smarter-er AI** poniżej LuaCs na liście modów. Przy rozgrywce wieloosobowej pakiet i C# muszą działać również po stronie serwera. Klient potrzebuje wtyczki, żeby zobaczyć kategorię AI i panel ustawień.
3. Po rozpoczęciu rozgrywki wybierz członka załogi i otwórz menu rozkazów. Wybierz **AI → Praca automatyczna** lub pojedynczy rozkaz z tej kategorii.
4. Ustawienia są pod **Esc → Ustawienia → Smarter-er AI**. W trybie wieloosobowym panel udostępnia edycję osobom z uprawnieniem **ManageSettings**. Zapis znajduje się w `ModSettings/SmarterCrew.json` w katalogu klienta dla trybu jednoosobowego i w katalogu serwera dla trybu wieloosobowego.

## Przydział pracy

Priorytet `1` jest najwyższy. Do ustawionego priorytetu mod dolicza premię roli i bliskości oraz pilność celu. Brak sprzętu i zagrożenie obniżają wynik. Jeśli dojście do celu jest niemożliwe albo brakuje ochrony, którą NPC może zdobyć, zadanie nie dostaje przydziału. Cel przydzielony jednemu NPC jest rezerwowany. Każdy automatyczny typ pracy można włączyć albo wyłączyć, a rolę można wykluczyć przez jej identyfikator, np. `captain,assistant`. Premie podaje się w postaci `mechanic=15,engineer=10`.

Katalog pobiera polecenia z załadowanej gry, w tym z DLC. Polecenia sterujące i kontekstowe takie jak odwołanie rozkazu albo oznaczenie ręcznie wskazanego przedmiotu do recyklingu nadal wydaje gracz. Operacje takie jak automatyczne sterowanie, ekspedycje i zgłoszenia wymagają włączenia ich w ustawieniach. Opcje wpisuje się jako identyfikatory podane w dymku danego pola.

## Wyposażenie i zapasy

Patrol, przygotowanie sprzętu, uzupełnianie tlenu, produkcję i recykling można zlecić także osobno. Produkcja uruchamia pojedynczą partię, gdy dla wpisu `id=ilość` jest niedobór i są dostępne składniki. Gra uwzględnia recepty wymagające talentu. Liczba sztuk w partii wynika z recepty. Przykładowo recepta na naboje rewolwerowe może wytworzyć 12 naraz. Puste butle liczą się do zapasu butli i mogą trafić do stacji napełniania. Ulepszanie działa dla jawnej listy identyfikatorów i tylko gdy można zagwarantować wyższą jakość. Recykling korzysta z dekonstruktora i zachowuje minimalny zapas. Domyślnie wybiera gorsze egzemplarze z listy przedmiotów do recyklingu.

Role standardowe to `captain`, `securityofficer`, `medicaldoctor`, `mechanic`, `engineer` i `assistant`. Modyfikacje wyposażenia mogą wymagać zmiany identyfikatorów w ustawieniach.

- [LuaCsForBarotrauma w Warsztacie Steam](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234)
- [Dokumentacja Luatrauma](https://luatrauma.github.io/Luatrauma.Docs/)
