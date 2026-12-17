# Get Back To Work!

Mod załogi dla Barotraumy 1.15.40.0 i LuaCsForBarotrauma 1.0.125.

Wersja 1.0.6 naprawia awarię podczas wyszukiwania wycieków i uszkodzonych urządzeń po aktualizacji gry. W grze wieloosobowej zaktualizuj mod na serwerze i u wszystkich graczy.

## Instalacja i ustawienia

1. Skopiuj folder `Get Back To Work!` do `LocalMods` Barotraumy. Otwórz lokalne mody, włącz LuaCsForBarotrauma, zezwól na uruchamianie C# i włącz **Get Back To Work!** poniżej LuaCs.
2. W rundzie wybierz bota i wydaj rozkaz **AI → Get Back To Work!**. Aktualne zadanie pojawi się na liście załogi i w dymku rozkazu.
3. Otwórz **Esc → Ustawienia → Ustawienia modyfikacji → Get Back To Work!**. W tabeli **Rozkazy załogi** zaznaczone pole oznacza, że klasa może wykonać dany rozkaz. Zmiany zatwierdza przycisk **Zapisz**.
4. W zakładce **Opcje** można włączyć zakładanie sprzętu oddechowego rannym i ewakuację nieprzytomnych, a także wybrać role, które mogą pomagać.

W multiplayerze LuaCs i mod muszą działać u graczy i na serwerze. Boty przydziela serwer. Ustawienia może zapisać osoba z uprawnieniem **ManageSettings**. Plik `ModSettings/GetBackToWork.json` powstaje na serwerze w multiplayerze i lokalnie w singleplayerze.

## Kolejka

Tabela pokazuje rozkazy, które można wydać poszczególnym botom w menu gry. Każda z sześciu ról ma własny przełącznik dla każdego pokazanego rozkazu. Wyłączenie zadania usuwa je z automatycznych przydziałów i wstrzymuje odpowiadające mu rozkazy bota zarządzanego przez mod. Ponowne włączenie pozwala wznowić pracę.

Boty same wykrywają m.in. wycieki, pożary, uszkodzony sprzęt, rannych, intruzów i braki paliwa lub zapasów. Zadania wymagające decyzji gracza, np. podążanie, czekanie i wybór kursu, korzystają z normalnych poleceń gry. Polecenia sterujące i przygotowawcze mogą zawierać wariant wybrany przez gracza. Znaczniki i odwoływanie rozkazów działają w menu gry.

Specjalizacja daje premię do przydziału. Mechanik ma pierwszeństwo przy podobnej odległości od wycieku, a medyk przy podobnej odległości od rannego. Bliższy bot z narzędziem albo właściwym lekiem może otrzymać pracę. Bot rezerwuje cel do zakończenia, utraty możliwości działania lub przerwania przez pilniejsze zadanie.

W **Opcjach** ustawienie **Ochrona rozpoczętego zadania (s)** określa, jak długo bot trzyma się bieżącej pracy, zanim może ją zastąpić pilniejszym przydziałem. Domyślna wartość to 8 sekund aktywnej pracy. Przy przerwanym zadaniu bot odczeka do 2 sekund przed kolejnym zwykłym przydziałem. Awarie i rozkazy gracza mają pierwszeństwo. Wartość 0 przywraca przełączanie według samych priorytetów kolejki.

Sprzątanie i regulacja ładowania baterii mają najniższy priorytet w kolejce. Bot dostaje przedmiot i odpowiedni schowek w jednym przydziale. Schowek jest zarezerwowany do końca transportu. Jeśli schowek przestanie być dostępny, bot może dokończyć transport do innego miejsca. Przedmioty bez preferowanego schowka mogą trafić do zgodnego pojemnika.

Boty ustawiają ładowanie zgodnie z dostępnymi krokami regulacji baterii. Automatyczna regulacja pomija baterie z podłączonym wejściem sterującym `set_rate`.

Dekonstrukcja rezerwuje maszynę na czas transportu. Ogrodnictwo trafia do kolejki, gdy roślina wymaga pielęgnacji, i kończy się, gdy doniczka nie potrzebuje dalszej pracy.

Ratownik może wyposażyć nieprzytomnego w sprawną maskę lub kombinezon z tlenem. Jeśli ratownik ma na sobie maskę i znajdzie odpowiedni kombinezon z tlenem, może założyć go sobie i przekazać maskę rannemu. Ewakuacja kieruje nieprzytomnego do bezpiecznego pomieszczenia, preferując miejsce z medykiem lub odpowiednim lekiem. Droga musi pozwalać na przejście obu postaci.

- [LuaCsForBarotrauma w Warsztacie Steam](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234)

## Kompilacja w Windows

Po aktualizacji gry i LuaCs uruchom w katalogu repozytorium poniższe polecenie w PowerShell 7. Podaj ścieżkę do swojej instalacji gry.

```powershell
pwsh -File .\Build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Barotrauma'
```

Skrypt kompiluje obie biblioteki i sprawdza ich odwołania do gry przed zapisaniem w folderze moda w repozytorium. Sam test można uruchomić poleceniem `pwsh -File .\tests\Test-GameApi.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Barotrauma'`.
