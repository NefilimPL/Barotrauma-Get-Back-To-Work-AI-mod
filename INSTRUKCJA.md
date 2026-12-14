# Get Back To Work!

Mod załogi dla Barotraumy 1.15.38.1 i LuaCsForBarotrauma 1.0.124.

## Instalacja i ustawienia

1. Skopiuj folder `Get Back To Work!` do `LocalMods` Barotraumy. Otwórz lokalne mody, włącz LuaCsForBarotrauma, zezwól na uruchamianie C# i włącz **Get Back To Work!** poniżej LuaCs.
2. W rundzie wybierz bota i wydaj rozkaz **AI → Get Back To Work!**. Aktualne zadanie pojawi się na liście załogi i w dymku rozkazu.
3. Otwórz **Esc → Ustawienia → Ustawienia modyfikacji → Get Back To Work!**. W tabeli **Zadania według ról** kliknij ikonę zadania w kolumnie wybranej klasy. Zielona ikona oznacza, że klasa może wykonać zadanie. Zmiany zatwierdza przycisk **Zapisz**.
4. W zakładce **Opcje** można niezależnie włączyć albo wyłączyć zakładanie sprzętu oddechowego rannym i ewakuację nieprzytomnych.

W multiplayerze LuaCs i mod muszą działać u graczy i na serwerze. Boty przydziela serwer. Ustawienia może zapisać osoba z uprawnieniem **ManageSettings**. Plik `ModSettings/GetBackToWork.json` powstaje na serwerze w multiplayerze i lokalnie w singleplayerze. Ta wersja zaczyna z nową konfiguracją.

## Kolejka

Tabela pobiera polecenia z katalogu gry wraz z ich nazwami i ikonami. Każda z sześciu ról ma własny przełącznik dla każdego wpisu. Wyłączenie zadania usuwa je z automatycznych przydziałów i wstrzymuje odpowiadające mu rozkazy bota zarządzanego przez mod. Ponowne włączenie pozwala wznowić pracę.

Boty same wykrywają m.in. wycieki, pożary, uszkodzony sprzęt, rannych, intruzów i braki paliwa lub zapasów. Zadania wymagające decyzji gracza, np. podążanie, czekanie, wybór kursu i oznaczenie przedmiotu, korzystają z normalnych poleceń gry. Polecenia sterujące i przygotowawcze mogą zawierać wariant wybrany przez gracza. Gra zachowuje własną obsługę znaczników i odwoływania rozkazów. Ukryte wpisy gry są widoczne w tabeli, a ich działanie zależy od obsługi w grze.

Specjalizacja daje premię do przydziału. Mechanik ma pierwszeństwo przy podobnej odległości od wycieku, a medyk przy podobnej odległości od rannego. Bliższy bot z narzędziem albo właściwym lekiem może otrzymać pracę. Bot rezerwuje cel do zakończenia, utraty możliwości działania lub przerwania przez pilniejsze zadanie.

Ratownik może wyposażyć nieprzytomnego w sprawną maskę lub kombinezon z tlenem. Jeśli ratownik ma na sobie maskę i znajdzie odpowiedni kombinezon z tlenem, może założyć go sobie i przekazać maskę rannemu. Ewakuacja kieruje nieprzytomnego do bezpiecznego pomieszczenia, preferując miejsce z medykiem lub odpowiednim lekiem. Droga musi pozwalać na przejście obu postaci.

- [LuaCsForBarotrauma w Warsztacie Steam](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234)
