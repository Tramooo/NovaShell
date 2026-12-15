# Privacy

[Italiano sotto](#in-italiano)

NovaShell **does not go online, does not collect data, and sends nothing to anyone**.
The one thing that uses the network is receiving files from your phone, inside your home network and only when you ask.
This program will not transfer any information to other networked systems unless specifically requested by the user.

This data stays on your PC:

- **Notifications**: if you agree, NovaShell reads them from the Windows notification center to show them. Kept in memory only.
  Turn it off in Settings → Panels.
- **Media being played**: title, artist and cover, read from Windows for the dashboard. In memory only.
- **Sound coming out of the PC**: while the dashboard is open and something is playing, NovaShell measures how loud low and high sounds are,
  to move the bars around the cover. It never uses the microphone, and records nothing. Turn it off in Settings → Panels.
- **Open windows and installed apps**: needed by the bar, tiling and launcher.
- **Images of your windows**: while windows move, NovaShell shows a copy of them. In memory only, for less than a second.
- **Screen captures**: taken only when you ask. The image goes to the Windows clipboard, and is written to disk only if you choose Save,
  or Open, which uses a file in `%TEMP%\NovaShell` that the next Open deletes.
  If you ask for the text, Windows reads it on this PC and only the text goes to the clipboard.
- **What you copy**: NovaShell remembers the latest texts and images, to let you paste them again. In memory only: they are gone when it closes.
  What an app marks as private, as password managers do, is not read. Turn it off in Settings → Panels.
- **Files from your phone**: only while the panel with the code is open, and only on a network Windows treats as private. The PC accepts files from the first phone
  that scans the code, which is new every time, and saves them in `Downloads`. They are not encrypted on the way: others on the same network could read them.
- **Metrics in game**: while they are visible, NovaShell reads from Windows when the game draws each frame, and how busy the PC is.
  In memory only. Turn them off in Settings → Panels.
- **Network, Bluetooth and audio**: network name, local address, traffic speed, names of paired devices, audio outputs and apps using sound, read from Windows
  for the bar and its panels. In memory only.
- **Wallpapers**: NovaShell lists the pictures in the wallpaper folder, only while you are choosing one.
- **Your files**: the file manager reads the folder you are in, and the file you select to preview it. Searching reads names only. Folder sizes, and the programs that have a file open, are only kept in memory.
  It remembers how you view each folder, so `file.json` holds the paths of those folders. The error log never holds file names.
- **Names of your files**: to find them from the launcher, NovaShell lists the files on the disks of the PC, leaving out Windows, programs and app data. Names, folders, sizes and dates only, never the content.
  In memory only. Turn it off in Settings → Panels.
- **Win and volume keys**: NovaShell intercepts the keyboard to recognise them. It does not record what you type.
- **Files in `%LOCALAPPDATA%\NovaShell`**: settings, error log, where each window was (process names, never titles), and what is needed to put Windows back as it was.
  The *Uninstall* button deletes them.

Apps you open from NovaShell follow their own privacy rules.

## In italiano
NovaShell **non si collega a internet, non raccoglie dati e non invia niente a nessuno**.
L'unica cosa che usa la rete è ricevere file dal telefono, dentro la rete di casa e solo quando lo chiedi tu.

Questi dati restano sul tuo PC:

- **Notifiche**: se lo consenti, NovaShell legge quelle del centro notifiche di Windows per mostrarle. Le tiene solo in memoria.
  Si disattiva in Impostazioni → Pannelli.
- **Musica in riproduzione**: titolo, artista e copertina, letti da Windows per la dashboard. Solo in memoria.
- **Audio in uscita dal PC**: con la dashboard aperta e un brano in riproduzione, NovaShell misura quanto sono forti i suoni bassi e acuti,
  per muovere le barre attorno alla copertina. Non usa mai il microfono e non registra niente. Si disattiva in Impostazioni → Pannelli.
- **Finestre aperte e app installate**: servono a barra, tiling e launcher.
- **Immagini delle finestre**: mentre le finestre si muovono NovaShell ne mostra una copia. Solo in memoria, per meno di un secondo.
- **Catture dello schermo**: solo quando le chiedi tu. L'immagine va negli appunti di Windows, e su disco solo se scegli Salva,
  oppure Apri, che usa un file in `%TEMP%\NovaShell` cancellato dall'Apri successivo.
  Se chiedi il testo, lo legge Windows su questo PC e negli appunti va solo il testo.
- **Ciò che copi**: NovaShell ricorda gli ultimi testi e immagini, per incollarli di nuovo. Solo in memoria: quando si chiude spariscono.
  Ciò che un programma segna come riservato, come fanno i gestori di password, non viene letto. Si disattiva in Impostazioni → Pannelli.
- **File dal telefono**: solo finché il riquadro con il codice è aperto, e solo in una rete che Windows considera privata. Il PC accetta file dal primo telefono
  che inquadra il codice, ogni volta nuovo, e li salva in `Download`. Nel tragitto non sono cifrati: chi è nella stessa rete potrebbe leggerli.
- **Metriche in gioco**: mentre si vedono, NovaShell legge da Windows quando il gioco disegna ogni fotogramma e quanto lavora il PC.
  Solo in memoria. Si disattivano in Impostazioni → Pannelli.
- **Rete, Bluetooth e audio**: nome della rete, indirizzo locale, velocità del traffico, nomi dei dispositivi associati, delle uscite audio e dei programmi che usano l'audio,
  letti da Windows per la barra e i suoi riquadri. Solo in memoria.
- **Sfondi**: NovaShell elenca le immagini nella cartella degli sfondi, solo mentre ne scegli uno.
- **I tuoi file**: l'esplora file legge la cartella in cui sei, e il file che scegli per mostrarne l'anteprima. La ricerca legge solo i nomi. Il peso delle cartelle, e i programmi che tengono aperto un file, restano solo in memoria.
  Ricorda come guardi ogni cartella, quindi `file.json` contiene i percorsi di quelle cartelle. Nel log degli errori non finiscono nomi di file.
- **Nomi dei tuoi file**: per trovarli dal launcher, NovaShell elenca i file sui dischi del PC, senza Windows, programmi e dati delle app. Solo nomi, cartelle, dimensioni e date, mai il contenuto.
  Solo in memoria. Si disattiva in Impostazioni → Pannelli.
- **Tasto Win e tasti volume**: NovaShell intercetta la tastiera per riconoscerli. Non registra ciò che scrivi.
- **File in `%LOCALAPPDATA%\NovaShell`**: impostazioni, log degli errori, dove stavano le finestre (nomi dei processi, mai i titoli) e quanto serve a rimettere Windows com'era.
  Il pulsante *Disinstalla* li cancella.

Le app che apri da NovaShell seguono le loro regole sulla privacy.
