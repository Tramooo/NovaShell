# NovaShell

[English](README.md) · **Italiano**

Una shell personalizzata per Windows: sostituisce barra, menu Start e aspetto di `explorer.exe`.
Si ispira a [Hyprland](https://github.com/hyprwm/Hyprland) e [caelestia-dots](https://github.com/caelestia-dots), senza usarne il codice.
È scritta in WPF su .NET 10 e usa [ManagedShell](https://github.com/cairoshell/ManagedShell)
per le parti di basso livello: icone di sistema (tray), elenco delle finestre e spazio riservato alla barra.

> **Realizzata con l'IA**: l'intero progetto, dal codice alla documentazione, è stato realizzato con l'uso dell'intelligenza artificiale.

> **Stato**: anteprima, provata in una macchina virtuale e su un PC con due schermi.

![Tre finestre disposte a riquadri](docs/tiling.png)

I workspace scorrono con il mouse (`Win` + tasto centrale):

![Trascinare da un workspace al successivo](docs/workspace.gif)

| Dashboard | Launcher |
|---|---|
| ![Dashboard](docs/dashboard.png) | ![Launcher](docs/launcher.png) |
| **Sfondi** | **Impostazioni** |
| ![Scelta dello sfondo](docs/sfondi.png) | ![Impostazioni](docs/impostazioni.png) |

## Scaricarla

Dalla pagina [Releases](https://github.com/Tramooo/NovaShell/releases): estrai lo zip in una cartella e apri `NovaShell.exe`.
Serve Windows 11 a 64 bit. Non è ancora firmata, quindi Smart App Control la blocca. Se puoi, provala prima in una macchina virtuale.

## Cosa cambia in Windows

Al primo avvio NovaShell lo spiega e chiede il consenso; prima non tocca nulla. Finché è aperta:
- nasconde la barra delle applicazioni;
- sposta e ridimensiona le finestre;
- usa il tasto `Win`;
- se vuoi, cambia modalità scura e colore principale di Windows, legge le notifiche e parte all'accensione.

Uscendo (`Ctrl+Alt+Shift+Q`) rimette tutto com'era. Non si collega a internet: vedi [PRIVACY.md](PRIVACY.md).

**Per disinstallarla**: Impostazioni (`Win+Alt+,`) → Sistema → *Disinstalla*, poi cancella la cartella del programma.

## Cosa c'è già

- **Cornice arrotondata** intorno allo schermo: le finestre massimizzate restano dentro.
- **Sfondo**: è quello di Windows. Nel launcher scrivi `>sfondi` per vedere le miniature: scorrendole con le frecce NovaShell prova
  i loro colori, `Invio` conferma, `Esc` annulla. Prende le immagini da `Immagini\Wallpapers` o `Immagini\Sfondi` e quelle di Windows,
  oppure da una cartella scelta nelle impostazioni.
- **Orologio** grande sullo sfondo, in quattro posizioni. Si toglie dalle impostazioni.
- **Colori automatici**: tutto il tema è ricavato dallo sfondo.
- **Barra verticale a sinistra** con:
  - pulsante del launcher;
  - finestre aperte (clic per attivare o minimizzare, rotellina o clic destro per chiudere);
  - orologio;
  - icone di sistema funzionanti;
  - pulsante di sessione.
- **Pannelli animati** che escono dalla cornice. Si chiudono con `Esc`, cliccando altrove o allontanando il mouse:
  - **dashboard** in alto: calendario, musica con le barre che la seguono, CPU, RAM e disco. Mouse sul bordo alto o clic sull'orologio;
  - **notifiche e controlli rapidi** a destra: Wi-Fi, Bluetooth, avvisi, tiling. `Win+A` o clic sulla campanella;
  - **volume e luminosità** a destra. Mouse sul bordo destro. La luminosità compare solo se lo schermo la supporta;
  - **sessione** a sinistra: blocca, disconnetti, riavvia, spegni, impostazioni. Clic sul pulsante in basso.
- **Italiano e inglese**: segue la lingua di Windows, oppure si sceglie in Impostazioni → Sistema.
- **Impostazioni** (`Win+Alt+,`): colori, cornice, animazioni, tiling, pannelli e scorciatoie. Si applicano subito.
  Sono salvate in `%LOCALAPPDATA%\NovaShell\impostazioni.json`.
- **Notifiche**: avviso in alto a destra ed elenco nel pannello. Per non vedere anche gli avvisi di Windows,
  attiva lì *Non disturbare*. Mentre giochi a schermo intero gli avvisi restano in silenzio, anche se usi l'altro schermo:
  alla fine uno solo li riassume, e un clic apre l'elenco.
- **Tiling** come Hyprland: ogni nuova finestra divide in due quella attiva, e le altre
  scivolano al loro posto.
- **Tre disposizioni**: spirale, principale e pila (una finestra grande e le altre accanto), colonne. Si sceglie in Impostazioni → Finestre;
  `Win+Alt+O` la cambia solo nel workspace in uso. Su uno schermo verticale si girano per il lato lungo.
- **Regole per le app** (Impostazioni → Finestre): per ogni programma scegli se resta libero, in quale workspace e su quale schermo si apre.
- **9 workspace** per ogni schermo, con indicatore nella barra (clic o rotellina per cambiare). Scorrono in verticale, e con il mouse si trascinano.
  Se NovaShell si riavvia, le finestre ancora aperte tornano nel loro workspace e al loro posto.
- **Workspace a scomparsa**: metti da parte delle finestre e richiamale al centro dello schermo, sopra quello che stai facendo.
  Spariscono da sole se cambi workspace o clicchi fuori. Con una regola un programma si apre sempre lì.
- **Panoramica dei workspace**: tutti i workspace dello schermo in colonna, con le finestre in diretta, e accanto in grande quello scelto. Un clic per andarci; trascinando una finestra la si sposta, anche dentro e fuori da quello a scomparsa.
- **Metriche in gioco**: quando un gioco è a schermo intero, una linguetta sul bordo in alto mostra FPS, uso e temperatura della scheda video, processore e memoria. I clic passano al gioco. `Win+Shift+F` passa da complete a solo FPS a nascoste; posizione e dati si scelgono in Impostazioni → Pannelli.
  Nel gioco non entra niente. Sullo schermo intero esclusivo non si vede: serve la finestra senza bordi. Per gli FPS Windows vuole che l'account sia nel gruppo `Performance Log Users`.
- **Cattura dello schermo**: lo schermo si ferma; trascini una zona, clicchi una finestra o premi `Invio` per tutto lo schermo. L'immagine va subito negli appunti e un avviso permette di salvarla o aprirla.
  Con `T` prima di scegliere, o con *Testo* nell'avviso, si copia invece il **testo** che c'è dentro, letto sul PC da Windows. Codice e indirizzi web vanno ricontrollati. Sopra un gioco a schermo intero si apre invece lo strumento di Windows.
- **Appunti nel launcher**: `Win+V` mostra gli ultimi testi e immagini copiati. Scrivi per cercare, `Invio` incolla, `Canc` toglie. Restano solo in memoria, e ciò che i gestori di password segnano come riservato non viene letto.
- **Foto e file dal telefono**: scrivi `>telefono` nel launcher e inquadra il codice con la fotocamera. Non serve un'app, né su iPhone né su Android. I file vanno in `Download`.
  Funziona solo nella rete di casa, finché il riquadro è aperto e per il primo telefono che inquadra il codice. Fino al PC i file viaggiano non cifrati.
- **Esplora file** (`Win+E`, o `>file` nel launcher): cartelle in elenco o a miniature, anteprima di immagini, testi, PDF, audio e video (più elementi scelti si vedono in piccolo, uno accanto all'altro), filtro mentre scrivi
  e, con `Invio`, ricerca nelle sottocartelle. Ogni cartella ricorda la sua vista. Copie, spostamenti e Cestino li fa Windows, quindi `Ctrl+Z` annulla e il menu con le opzioni di Windows resta a un clic.
  Scegliendo una cartella ne vedi il peso, e in ordine di peso le più pesanti salgono in cima. `F3` apre una seconda cartella nella stessa finestra: `Tab` cambia lato, `F5` copia e `F6` sposta nell'altra.
  Se un file non si può eliminare, spostare o rinominare perché è in uso, dice quale programma lo tiene aperto e ti ci porta.
  In Impostazioni → Sistema puoi farlo aprire anche dagli altri programmi, finché NovaShell è aperta. Se non risponde si apre Esplora file di Windows, e dopo due guasti in un minuto le cartelle tornano a lui.
- **Più schermi**: ognuno ha barra, cornice, pannelli e workspace suoi. Se ne scolleghi uno, le sue finestre passano
  al principale e tornano quando lo ricolleghi.
- **Controlli di Windows** nella barra: lingua della tastiera, rete, Bluetooth, volume e batteria. Clic per aprire un riquadro accanto all'icona, clic destro per le impostazioni,
  rotellina sul volume per regolarlo. I riquadri mostrano indirizzo e velocità della rete, dispositivi Bluetooth associati, volume di ogni programma (clic sull'icona per il muto), uscite audio
  (clic per cambiarla) e carica della batteria. Quello della tastiera passa alla lingua successiva e compare se ne hai più di una; la predefinita si sceglie con il clic destro, in *Impostazioni avanzate della tastiera*. I tasti volume della tastiera mostrano il pannello di NovaShell invece di quello di Windows. Le icone dei programmi in background sono in un gruppo a parte.
- **Colori di Windows** presi dallo sfondo: modalità scura e colore principale. Uscendo tornano i tuoi.
- **Launcher** dal basso (tasto `Win` oppure `Alt+Spazio`): cerca tra tutte le app installate, sia classiche sia dello Store.
  - Trova anche le finestre già aperte, in qualunque workspace: `Invio` ti ci porta.
  - Trova **file e cartelle** per nome, su tutti i dischi del PC: le parole valgono in qualsiasi ordine. `Invio` apre, `Ctrl+Invio` mostra la cartella che lo contiene; di programmi e script `Invio` mostra la cartella. Restano fuori file nascosti, Windows, programmi, dati delle app, giochi di Steam, rete e chiavette. Si spegne in Impostazioni → Pannelli.
  - Fa i conti: scrivi `12*3,5` o `200+10%`, e `Invio` copia il risultato.
  - Con `>` elenca i comandi: sfondi, impostazioni, file, cattura, appunti, telefono, tiling, disposizione, blocca, riavvia, spegni. Per gli ultimi due serve un secondo `Invio`.
  - Frecce per muoverti, `Invio` per aprire, `Esc` per chiudere.
- **Avvio automatico** dei programmi quando manca explorer (chiavi `Run` e `RunOnce`, cartelle Esecuzione automatica).
  - Rispetta le voci disattivate da Gestione attività.
- **Vie di fuga**:
  - `Ctrl+Alt+Shift+E` chiude NovaShell e riapre explorer;
  - `Ctrl+Alt+Shift+Q` chiude NovaShell e fa ricomparire la taskbar di Windows.
- **Log degli errori** in `%LOCALAPPDATA%\NovaShell\novashell.log`.

## Scorciatoie

Tiling, workspace e tasto `Win` sono attivi solo nelle modalità 2 e 3 (vedi sotto).

| Tasti | Azione |
|---|---|
| `Win` | Launcher |
| `Win+A` | Notifiche e controlli rapidi |
| `Win+Alt+C` | Dashboard |
| `Win+Alt+,` | Impostazioni di NovaShell |
| `Win+E` | Esplora file |
| `Win+T` | Terminale |
| `Win+B` | Browser predefinito |
| `Win+frecce` | Passa alla finestra accanto |
| `Win+Shift+frecce` | Scambia la finestra con quella accanto, o la porta sullo schermo accanto |
| `Win+Ctrl+Shift+frecce` | Ridimensiona |
| `Win+1…9` | Cambia workspace |
| `Win+Shift+1…9` | Porta la finestra in un altro workspace |
| `Win+Z` | Mostra o nasconde il workspace a scomparsa |
| `Win+Shift+Z` | Mette da parte la finestra, o la riporta nel workspace in uso |
| `Win+Tab` | Mostra tutti i workspace: frecce per scegliere, `Invio` per andarci, `Esc` per chiudere |
| `Win+Shift+F` | In gioco: metriche complete, solo FPS o nascoste |
| `Win+Shift+S` | Cattura lo schermo (`T`: copia il testo) |
| `Win+V` | Incolla qualcosa copiato prima |
| `Win+rotellina` | Workspace precedente o successivo, sullo schermo del mouse |
| `Win+Shift+rotellina` | Lo stesso, portando la finestra |
| `Win`+tasto centrale, trascinando | Il workspace segue il mouse: oltre un quarto dello schermo, o con un colpo veloce, si cambia |
| `Win+Alt+Invio` | Ingrandisci o ripristina |
| `Win+Alt+V` | Finestra libera, o di nuovo a riquadro |
| `Win+Alt+P` | Sospende o riattiva il tiling |
| `Win+Alt+O` | Cambia disposizione nel workspace in uso |
| `Win+Q` | Chiudi finestra |

Tranne launcher, frecce e workspace, si cambiano tutte dalle impostazioni. `Win+L` e `Win+G` restano di Windows.

I gesti con `Win` e il mouse si tolgono in Impostazioni → Finestre, e con un gioco a schermo intero sono spenti.

Con il mouse: trascina una finestra su un'altra per scambiarle, su un altro schermo per portarcela, o un bordo per ridimensionare.
Le altre combinazioni (`Win+S`, `Win+R`, `Win+Ctrl+frecce`, …) restano quelle di Windows.

Limiti:
- le finestre dei programmi avviati come amministratore non si possono spostare, e mentre una è attiva le scorciatoie non rispondono;
- le finestre non scendono sotto la misura minima della loro app: si sovrappongono solo quando sullo schermo non c'è più posto per tutte.
- di una cartella in uso l'esplora file controlla i file che contiene, non chi tiene aperta la cartella stessa (per esempio un terminale);
- i programmi che avviano direttamente `explorer.exe`, il Cestino e il Pannello di controllo aprono sempre Esplora file di Windows.

Se NovaShell si chiude di colpo, riavviala oppure lancia `NovaShell.exe --restore`:
riporta in vista le finestre nascoste e, il secondo, anche taskbar, colori di Windows e programma che apre le cartelle.

## Tre modi di usarla

### 1. Sviluppo: accanto a explorer (sicuro)

```powershell
dotnet run --project src\NovaShell -- --beside
```

La barra si mette a sinistra e le finestre massimizzate le lasciano spazio. La taskbar di Windows resta dov'è.

### 2. Sopra a explorer nascosto (consigliato)

È quello che succede aprendo `NovaShell.exe`. Per farla partire con Windows basta l'interruttore in
Impostazioni → Sistema, oppure gli script qui sotto. La taskbar è nascosta. Explorer resta attivo sotto, quindi Impostazioni,
app UWP e scorciatoie come `Win+E` funzionano. Nella VM explorer e i suoi processi usano circa 210 MB di RAM,
NovaShell circa 80.

```powershell
.\scripts\publish.ps1
.\scripts\install-shell.ps1
```

In Impostazioni → Sistema, **Per prima** la fa partire prima di explorer: lo sfondo copre lo schermo finché la barra
non è pronta, ed explorer si carica dietro senza vedersi. Se NovaShell non riesce a partire, riapre explorer.
Se si blocca del tutto e lo schermo resta vuoto: `Ctrl+Alt+Canc` → *Disconnetti*, poi rientra; quella volta explorer parte in vista.
Con gli script: `install-shell.ps1 -PerPrima`.

### 3. Senza explorer

NovaShell prende il posto di explorer. Usa meno RAM, ma **Impostazioni**, **Calcolatrice** e le altre app UWP
non si aprono, perché si appoggiano a una parte di Windows che vive dentro explorer.

```powershell
.\scripts\install-shell.ps1 -SenzaExplorer
```

Le modalità 2 e 3 valgono solo per il tuo utente, dopo esserti disconnesso e rientrato.
**Provale prima in una macchina virtuale Hyper-V.** Per tornare indietro:
- `.\scripts\restore-explorer.ps1`, poi disconnettiti e rientra;
- se vedi uno schermo vuoto: `Ctrl+Alt+Canc` → Gestione attività → *Esegui nuova attività* → `powershell`,
  poi lancia `restore-explorer.ps1`.

## Provarla in una macchina virtuale

### Una volta sola, sul tuo PC

1. **Attiva Hyper-V**: apri PowerShell come amministratore nella cartella del progetto, esegui
   `powershell -ExecutionPolicy Bypass -File scripts\vm\enable-hyperv.ps1` e riavvia.
2. **Scarica l'ISO di Windows 11** dal sito Microsoft ("Download Windows 11 Disk Image (ISO)").
3. **Crea la VM**, sempre come amministratore:
   `powershell -ExecutionPolicy Bypass -File scripts\vm\create-vm.ps1 -IsoPath "C:\...\Win11.iso"`
4. **Installa Windows nella VM**:
   - aprila da *Gestione Hyper-V*, premi *Avvia* e poi un tasto quando compare "Press any key…";
   - scegli *Non ho un codice Product Key* e l'edizione Pro. Per i test non serve attivarla.
5. **Nella VM, disattiva Smart App Control** (Sicurezza di Windows → Controllo app e browser),
   altrimenti blocca NovaShell come sul tuo PC. È una VM di prova, quindi non è un rischio.
6. **Crea un checkpoint** chiamato "Windows pulito": clic destro sulla VM → *Checkpoint*.
   Se rompi qualcosa, torni lì in pochi secondi.

### Ogni volta che vuoi provare una nuova versione

1. Sul tuo PC: `powershell -ExecutionPolicy Bypass -File scripts\publish.ps1`
2. Chiudi NovaShell nella VM (`Ctrl+Alt+Shift+Q`), poi dal tuo PC copiala in `C:\NovaShell`:
   `powershell -ExecutionPolicy Bypass -File scripts\vm\deploy.ps1`
3. Doppio clic su `NovaShell.exe`. Per la prova più prudente, accanto alla taskbar: `NovaShell.exe --beside`.
4. Poi all'avvio di Windows:
   - nella VM esegui `powershell -ExecutionPolicy Bypass -File C:\NovaShell\install-shell.ps1`;
   - disconnettiti e rientra.
5. Per tornare indietro: `Ctrl+Alt+Shift+E`, oppure `restore-explorer.ps1`, oppure ripristini il checkpoint.

## Struttura

| File | Cosa fa |
|---|---|
| `App.xaml` | Stili comuni e colori di partenza |
| `Services/Lang.cs` | Testi in italiano e inglese |
| `Services/Config.cs` | Preferenze salvate |
| `Services/Autostart.cs` | Avvio con Windows |
| `Services/ExplorerHost.cs`, `Views/CoverWindow.cs` | Avvio prima di explorer: lo carica dietro a una copertura |
| `Views/WelcomeWindow.cs` | Primo avvio: cosa cambia e consensi |
| `Services/Shortcuts.cs` | Azioni e combinazioni di tasti |
| `Services/NotificationService.cs`, `RadioService.cs` | Notifiche, Wi-Fi e Bluetooth |
| `Views/SettingsWindow.cs`, `QuickView.cs`, `BannerView.cs` | Impostazioni, pannello rapido, avvisi |
| `Services/Theme.cs` | Ricava la palette dallo sfondo |
| `Services/WindowsColors.cs` | Porta i colori nelle app di Windows e li ripristina |
| `Services/TaskbarGuard.cs` | Ricorda e ripristina la taskbar di Windows |
| `Tiling/WindowManager.cs` | Finestre, workspace e comandi |
| `Tiling/WindowAnimator.cs` | Movimento animato delle finestre |
| `Tiling/WindowSnapshot.cs` | Immagine ferma di una finestra che si stringe |
| `Tiling/WindowStage.cs` | Copia in diretta delle finestre mentre si muovono |
| `Tiling/WindowManager.Overview.cs`, `Views/OverviewWindow.cs` | Panoramica dei workspace |
| `Services/GameStats.cs`, `FrameCounter.cs`, `GpuStats.cs`, `Views/GameStrip.cs` | Metriche in gioco |
| `Services/ScreenShot.cs`, `Services/ScreenText.cs`, `Views/CaptureWindow.cs` | Cattura dello schermo e del testo |
| `Services/ClipboardHistory.cs` | Ciò che è stato copiato, per il launcher |
| `Services/PhoneReceiver.cs`, `PhonePage.cs`, `QrCode.cs`, `Views/PhoneView.cs` | Foto e file dal telefono |
| `Services/SystemStatus.cs` | Rete, Bluetooth, volume e batteria per la barra |
| `Tiling/TileTree.cs` | Come si divide lo spazio |
| `Views/StatusStrip.cs`, `PopoutView.cs` | Icone di rete, Bluetooth, volume e batteria e i loro riquadri |
| `Services/Connections.cs` | Dettagli della rete e dispositivi Bluetooth |
| `Views/WallpaperPicker.xaml`, `DesktopClock.cs` | Scelta dello sfondo e orologio sul desktop |
| `Controls/WorkspaceStrip.cs` | Indicatore dei workspace |
| `Services/Wallpaper.cs` | Legge e cambia lo sfondo di Windows |
| `App.xaml.cs` | Avvio, modalità shell o sviluppo, scorciatoie, uscita |
| `Views/SideBar` | La barra verticale |
| `Views/ScreenFrame.cs` | Bordi e angoli della cornice |
| `Views/WallpaperWindow.cs` | Lo sfondo, solo senza explorer |
| `Views/Drawers.cs` | Quali pannelli ci sono e da dove escono |
| `Views/Drawer.cs` | Finestra di un pannello: apertura, chiusura, focus |
| `Controls/DrawerPanel.cs` | Forma animata del pannello |
| `Views/LauncherView`, `DashboardView`, `LevelsView`, `SessionView` | Contenuto dei pannelli |
| `Services/MediaService.cs`, `AudioService.cs`, `BrightnessService.cs`, `SystemStats.cs` | Musica, volume, luminosità, risorse |
| `Services/AppCatalog.cs` | Elenco, icone e avvio delle app (`shell:AppsFolder`) |
| `Files/FileNames.cs` | I nomi dei file, per cercarli dal launcher |
| `Services/Calculator.cs` | I conti del launcher |
| `Services/StartupRunner.cs` | Programmi in esecuzione automatica |
| `Services/HotkeyService.cs` | Scorciatoie globali |
| `Services/WinKeyService.cs` | Il tasto Win apre il launcher |

## Prossimi passi

- Notifiche in modalità senza explorer: da verificare.

## Code signing policy

Le versioni **non sono ancora firmate**: dove è attivo Smart App Control, Windows le blocca. Non disattivarlo per NovaShell.
Per ora la firma non c'è. [SignPath Foundation](https://signpath.org), che firma gratis i progetti open source,
chiede un progetto più conosciuto: ripresenteremo la domanda quando NovaShell avrà più utenti.

Ogni versione nasce dal codice pubblico con `.github/workflows/build.yml`. Privacy: [PRIVACY.md](PRIVACY.md).

## Licenza

Copyright (C) 2026 NovaShell contributors

NovaShell è software libero: puoi ridistribuirla e modificarla secondo la [GNU General Public License](LICENSE),
versione 3 o successiva. Chi distribuisce una versione modificata deve renderne disponibile il codice con la stessa licenza.
È distribuita **senza alcuna garanzia**.

*Additional permission under GNU GPL version 3 section 7: you may combine NovaShell with the Microsoft .NET runtime,
WPF, Windows Forms and Windows SDK .NET projections, and convey the resulting work, even where those components
are covered by Microsoft license terms.*

I componenti di altri sono elencati in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
