# Barotrauma Smarter-er AI

Pakiet lokalny dla Barotraumy 1.15.34.1 i wtyczki LuaCsForBarotrauma 1.0.121.

## Instalacja

1. Skopiuj folder `Barotrauma Smarter-er AI` do folderu `LocalMods` instalacji Barotraumy. Kopia powinna zawierać `filelist.xml` bezpośrednio w głównym folderze pakietu.
2. Włącz wtyczkę **LuaCsForBarotrauma** i zezwól w ustawieniach LuaCs na uruchamianie C#. Włącz **Barotrauma Smarter-er AI** poniżej LuaCs na liście modów. Przy rozgrywce wieloosobowej pakiet i C# muszą działać również po stronie serwera. Klient potrzebuje wtyczki, żeby zobaczyć kategorię AI i panel ustawień.
3. Po rozpoczęciu rozgrywki otwórz menu rozkazów bota i wybierz **AI → Praca automatyczna**. Bieżące zadanie pojawi się pod imieniem bota i w dymku rozkazu.
4. Otwórz **Esc → Ustawienia → Ustawienia modyfikacji → Barotrauma Smarter-er AI**. W zakładce **Zadania** możesz zmienić priorytety i włączać zadania, a w zakładce **Premie ról** zmienić premię dla wybranego zadania. Kliknij **Zapisz AI**. W grze wieloosobowej edycja wymaga uprawnienia **ManageSettings**. Zapis trafia do `ModSettings/SmarterCrew.json` po stronie klienta w grze jednoosobowej i po stronie serwera w grze wieloosobowej.

## Przydział pracy

Priorytet `1` jest najwyższy w swojej grupie pilności. Mod uwzględnia rolę, bliskość i zagrożenie. Premia zwiększa szansę przydziału określonej roli, a inni członkowie załogi mogą przejąć zadanie. Bot rezerwuje cel do zakończenia pracy. Zadanie o wyższej pilności może ją przerwać. Dotyczy to między innymi pustego reaktora, pożaru i ratowania nieprzytomnych.

Ochrona szuka broni, amunicji i opancerzenia, a w razie zagrożenia broni załogi. Mechanicy, medycy i inżynierowie próbują się wycofać, gdy mają bezpieczną drogę. Uzbrojone boty trzymają dystans, gdy mogą prowadzić ostrzał. Sprzątanie obejmuje luźne przedmioty i dostępne wyposażenie poległych.

## Wyposażenie i zapasy

Patrol, sprzęt oddechowy, uzupełnianie tlenu, produkcja i recykling wchodzą w skład rozkazu **Praca automatyczna**. Parametry zapasów są w zakładce **Zaawansowane**. Produkcja uruchamia pojedynczą partię, gdy dla wpisu `id=ilość` jest niedobór i są dostępne składniki. Gra uwzględnia recepty wymagające talentu. Liczba sztuk w partii wynika z recepty. Puste butle liczą się do zapasu i mogą trafić do stacji napełniania. Ulepszanie działa dla listy identyfikatorów i tylko gdy można zagwarantować wyższą jakość. Recykling korzysta z dekonstruktora i zachowuje minimalny zapas.

Role standardowe to `captain`, `securityofficer`, `medicaldoctor`, `mechanic`, `engineer` i `assistant`. Modyfikacje wyposażenia mogą wymagać zmiany identyfikatorów w ustawieniach.

- [LuaCsForBarotrauma w Warsztacie Steam](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234)
- [Dokumentacja Luatrauma](https://luatrauma.github.io/Luatrauma.Docs/)
