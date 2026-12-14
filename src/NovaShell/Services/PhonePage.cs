using System.Text.Json;

namespace NovaShell.Services;

/// <summary>La pagina che il telefono apre per inviare foto e file. Sta tutta qui: non carica niente da internet.</summary>
public static class PhonePage
{
    /// <param name="colors">Sfondo, riquadri, testo, testo secondario, accento e testo sull'accento, come "#RRGGBB".</param>
    public static string Build(string[] colors)
    {
        string texts = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["wait"] = Lang.T("Collegamento…", "Connecting…"),
            ["ready"] = Lang.T("Collegato", "Connected"),
            ["off"] = Lang.T("Non collegato", "Not connected"),
            ["photos"] = Lang.T("Foto e video", "Photos and videos"),
            ["tap"] = Lang.T("Tocca per scegliere cosa inviare al PC", "Tap to choose what to send to the PC"),
            ["files"] = Lang.T("Altri file", "Other files"),
            ["more"] = Lang.T("Aggiungi foto", "Add photos"),
            ["sending"] = Lang.T("Invio al PC", "Sending to the PC"),
            ["keep"] = Lang.T("Tieni aperta questa pagina", "Keep this page open"),
            ["one"] = Lang.T("file sul PC", "file on the PC"),
            ["many"] = Lang.T("file sul PC", "files on the PC"),
            ["where"] = Lang.T("Nella cartella Download", "In the Downloads folder"),
            ["some"] = Lang.T("Non tutto è arrivato", "Not everything arrived"),
            ["full"] = Lang.T("Sul PC non c'è abbastanza spazio", "Not enough space on the PC"),
            ["retry"] = Lang.T("Riprova", "Try again"),
            ["sent"] = Lang.T("Inviato", "Sent"),
            ["failed"] = Lang.T("Non inviato", "Not sent"),
            ["queued"] = Lang.T("In attesa", "Waiting"),
            ["takenTitle"] = Lang.T("Codice già usato", "Code already used"),
            ["taken"] = Lang.T("Un altro telefono è già collegato. Sul PC chiudi il riquadro, riaprilo e inquadra il codice nuovo.", "Another phone is already connected. On the PC, close the panel, open it again and scan the new code."),
            ["goneTitle"] = Lang.T("Il PC non risponde", "The PC is not answering"),
            ["gone"] = Lang.T("Se hai chiuso il riquadro, riaprilo e inquadra il codice nuovo.", "If you closed the panel, open it again and scan the new code."),
        });
        return Template.Replace("%LANG%", Lang.IsItalian ? "it" : "en").Replace("%TEXTS%", texts)
            .Replace("%BACK%", colors[0]).Replace("%CARD%", colors[1]).Replace("%TEXT%", colors[2])
            .Replace("%SUBTLE%", colors[3]).Replace("%ACCENT%", colors[4]).Replace("%ON%", colors[5]);
    }

    private const string Template = """
        <!DOCTYPE html>
        <html lang="%LANG%">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
        <meta name="theme-color" content="%BACK%">
        <title>NovaShell</title>
        <style>
        :root { color-scheme: dark; --back: %BACK%; --card: %CARD%; --text: %TEXT%; --subtle: %SUBTLE%; --accent: %ACCENT%; --on: %ON% }
        * { box-sizing: border-box; -webkit-tap-highlight-color: transparent }
        [hidden] { display: none !important }
        html, body { height: 100% }
        body { margin: 0; background: var(--back); color: var(--text); font: 16px/1.4 system-ui, sans-serif; -webkit-user-select: none; user-select: none }
        main { height: 100vh; height: 100dvh; max-width: 560px; margin: 0 auto; display: flex; flex-direction: column;
               padding: env(safe-area-inset-top) 10px max(10px, env(safe-area-inset-bottom)) }
        header { display: flex; align-items: center; gap: 10px; padding: 14px 10px 12px; font-weight: 600 }
        header svg { width: 22px; fill: var(--accent) }
        #pill { margin-left: auto; display: flex; align-items: center; gap: 8px; font-size: 13px; font-weight: 400; color: var(--subtle) }
        #pill::before { content: ""; width: 8px; height: 8px; border-radius: 4px; background: var(--subtle) }
        #pill.on::before { background: var(--accent) }
        #panel { flex: 1; min-height: 0; display: flex; flex-direction: column; background: var(--card); border-radius: 28px; overflow: hidden }
        button { border: 0; margin: 0; font: inherit; color: inherit; background: none; cursor: pointer }
        button:active { opacity: .8 }
        button:focus-visible { outline: 3px solid var(--accent); outline-offset: -3px }
        .center { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; padding: 24px; width: 100% }
        .big { width: 132px; height: 132px; border-radius: 44px; display: grid; place-items: center; background: var(--accent); color: var(--on); margin-bottom: 28px }
        .big svg { width: 60px }
        .quiet { background: var(--back); color: var(--accent) }
        .center strong { font-size: 24px; font-weight: 600 }
        .center small { font-size: 15px; color: var(--subtle); margin-top: 6px; max-width: 300px }
        .pillbutton { min-height: 52px; border-radius: 26px; padding: 0 22px; font-weight: 600; background: var(--back) }
        .pillbutton.main { background: var(--accent); color: var(--on) }
        #home { flex: 1; display: flex; flex-direction: column; padding: 0 14px 14px }
        svg.line { fill: none; stroke: currentColor; stroke-width: 1.8; stroke-linecap: round; stroke-linejoin: round }
        #grid { flex: 1; min-height: 0; overflow-y: auto; display: grid; grid-template-columns: repeat(3, 1fr); gap: 6px; padding: 14px; align-content: start }
        .tile { position: relative; aspect-ratio: 1; border-radius: 16px; overflow: hidden; background: var(--back) }
        .tile canvas { width: 100%; height: 100%; object-fit: cover; display: block }
        .tile .file { position: absolute; inset: 0; padding: 10px; display: flex; flex-direction: column; justify-content: space-between; font-size: 12px; color: var(--subtle) }
        .tile .file svg { width: 26px; color: var(--accent) }
        .tile .file span { display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; overflow-wrap: anywhere }
        .tile.wait canvas, .tile.send canvas { opacity: .45 }
        .mark { position: absolute; right: 8px; top: 8px; width: 26px; height: 26px; border-radius: 13px; display: none; place-items: center; background: var(--accent); color: var(--on) }
        .mark svg { width: 16px; stroke-width: 2.6 }
        .tile.ok .mark, .tile.bad .mark { display: grid }
        .tile.bad .mark { background: var(--text); color: var(--back) }
        footer { padding: 14px 18px 16px; border-top: 1px solid var(--back) }
        #title { font-size: 18px; font-weight: 600 }
        #detail { font-size: 14px; color: var(--subtle); min-height: 20px }
        #bar { height: 8px; border-radius: 4px; background: var(--back); overflow: hidden; margin-top: 12px }
        #bar i { display: block; height: 100%; width: 0; border-radius: 4px; background: var(--accent) }
        .row { display: flex; gap: 8px; margin-top: 14px }
        .row button { flex: 1; padding: 0 12px }
        @media (min-width: 480px) { #grid { grid-template-columns: repeat(4, 1fr) } }
        </style>
        </head>
        <body>
        <main>
        <header>
        <svg viewBox="0 0 22 22" aria-hidden="true"><rect x="1" y="1" width="8" height="20" rx="3"/><rect x="12" y="1" width="9" height="9" rx="3"/><rect x="12" y="12" width="9" height="9" rx="3"/></svg>
        NovaShell <span id="pill" role="status"></span>
        </header>
        <div id="panel">
        <div id="problem" class="center" hidden>
        <span class="big quiet"><svg class="line" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="12" rx="2.5"/><path d="M8 20h8M12 16v4M9.5 7.5l5 5M14.5 7.5l-5 5"/></svg></span>
        <strong id="problemTitle"></strong><small id="problemText"></small>
        </div>
        <div id="home" hidden>
        <button id="photos" class="center">
        <span class="big"><svg class="line" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="3" width="18" height="18" rx="4"/><circle cx="8.5" cy="8.5" r="1.6"/><path d="M21 15.5l-4.6-4.6a1.5 1.5 0 0 0-2.1 0L4.5 20.5"/></svg></span>
        <strong id="photosText"></strong><small id="tap"></small>
        </button>
        <button id="files" class="pillbutton"></button>
        </div>
        <div id="grid" hidden></div>
        <footer id="foot" hidden>
        <div id="title" role="status"></div><div id="detail"></div>
        <div id="bar"><i id="fill"></i></div>
        <div class="row"><button id="retry" class="pillbutton main" hidden></button><button id="more" class="pillbutton"></button><button id="moreFiles" class="pillbutton"></button></div>
        </footer>
        </div>
        <input type="file" id="pickPhotos" accept="image/*,video/*" multiple hidden>
        <input type="file" id="pickFiles" multiple hidden>
        </main>
        <script>
        'use strict';
        const T = %TEXTS%, $ = id => document.getElementById(id), base = location.pathname.replace(/\/$/, '');
        const svg = path => '<svg class="line" viewBox="0 0 24 24" aria-hidden="true">' + path + '</svg>';
        const CHECK = svg('<path d="M5 12.5l4.5 4.5L19 7.5"/>'), BANG = svg('<path d="M12 6v7M12 17.5v.1"/>');
        const PAPER = svg('<path d="M6 3h8l5 5v13H6zM14 3v5h5"/>'), FILM = svg('<rect x="3" y="5" width="18" height="14" rx="3"/><path d="M10.5 9.5v5l4-2.5z"/>');
        let key;
        try { key = localStorage.getItem(base) } catch { }
        if (!key) {
            key = [...crypto.getRandomValues(new Uint8Array(16))].map(b => b.toString(16).padStart(2, '0')).join('');
            try { localStorage.setItem(base, key) } catch { }
        }
        for (const [id, text] of Object.entries({ photosText: T.photos, tap: T.tap, files: T.files, more: T.more, moreFiles: T.files, retry: T.retry })) $(id).textContent = text;

        const items = [];
        let sending = false;

        function pill(text, on) { $('pill').textContent = text; $('pill').className = on ? 'on' : '' }

        function problem(title, text) {
            pill(T.off, false);
            $('problemTitle').textContent = title;
            $('problemText').textContent = text;
            $('problem').hidden = false;
            $('home').hidden = $('grid').hidden = $('foot').hidden = true;
        }

        async function connect() {
            pill(T.wait, false);
            try {
                const answer = await fetch(base + '/hello', { method: 'POST', headers: { 'X-Key': key } });
                if (!answer.ok) return problem(T.takenTitle, T.taken);
                pill(T.ready, true);
                $('home').hidden = false;
            } catch { problem(T.goneTitle, T.gone) }
        }

        function mark(item, state) {
            item.tile.className = 'tile ' + state;
            item.tile.lastChild.innerHTML = state === 'bad' ? BANG : CHECK;
            item.tile.setAttribute('aria-label', item.file.name + ', ' + { wait: T.queued, send: T.sending, ok: T.sent, bad: T.failed }[state]);
        }

        function add(files) {
            if (!files.length) return;
            const fresh = [];
            for (const file of files) {
                const tile = document.createElement('div'), paper = document.createElement('div'), name = document.createElement('span');
                const badge = document.createElement('div');
                tile.setAttribute('role', 'img');
                paper.className = 'file'; badge.className = 'mark';
                paper.innerHTML = file.type.startsWith('video/') ? FILM : PAPER;
                name.textContent = file.name;
                paper.append(name); tile.append(paper, badge); $('grid').append(tile);
                const item = { file, tile, paper, loaded: 0, todo: true, ok: false };
                mark(item, 'wait');
                items.push(item); fresh.push(item);
            }
            $('home').hidden = true;
            $('grid').hidden = $('foot').hidden = false;
            pictures(fresh);
            run();
        }

        // Una alla volta e rimpicciolite: cinquanta foto intere insieme farebbero chiudere la pagina
        async function pictures(list) {
            for (const item of list) {
                if (!item.file.type.startsWith('image/')) continue;
                const url = URL.createObjectURL(item.file);
                try {
                    const image = new Image();
                    image.src = url;
                    await image.decode();
                    const canvas = document.createElement('canvas'), side = Math.min(image.naturalWidth, image.naturalHeight);
                    canvas.width = canvas.height = 260;
                    canvas.getContext('2d').drawImage(image, (image.naturalWidth - side) / 2, (image.naturalHeight - side) / 2, side, side, 0, 0, 260, 260);
                    item.paper.replaceWith(canvas);
                } catch { }
                finally { URL.revokeObjectURL(url) }
            }
        }

        const sum = field => items.reduce((total, i) => total + field(i), 0);

        function progress() {
            const all = sum(i => i.file.size), now = sum(i => i.loaded), part = all ? now / all : 1;
            $('fill').style.width = part * 100 + '%';
            $('title').textContent = T.sending;
            $('detail').textContent = items.filter(i => i.ok).length + '/' + items.length + ' · ' + Math.floor(part * 100) + '%' + ' · ' + T.keep;
        }

        function send(item) {
            return new Promise(done => {
                const request = new XMLHttpRequest();
                request.open('POST', base + '/file');
                request.setRequestHeader('X-Key', key);
                request.setRequestHeader('X-Name', encodeURIComponent(item.file.name.toWellFormed?.() ?? item.file.name));
                request.upload.onprogress = e => {
                    item.loaded = Math.min(e.loaded, item.file.size);
                    progress();
                };
                request.onloadend = () => {
                    item.ok = request.status === 200;
                    item.loaded = item.ok ? item.file.size : 0;
                    mark(item, item.ok ? 'ok' : 'bad');
                    done(request.status);
                };
                mark(item, 'send');
                if (item.tile.getBoundingClientRect().bottom > $('grid').getBoundingClientRect().bottom) item.tile.scrollIntoView({ block: 'nearest' });
                request.send(item.file);
            });
        }

        async function run() {
            if (sending) return;
            sending = true;
            $('retry').hidden = true;
            $('bar').hidden = false;
            let status = 200, worst = 200, item;
            while ((item = items.find(i => i.todo))) {
                item.todo = false;
                progress();
                status = await send(item);
                if (status !== 200) worst = status;
                if (status === 0 || status === 403) break;
            }
            sending = false;
            for (const i of items) if (!i.ok) { i.todo = false; mark(i, 'bad') }
            const arrived = items.filter(i => i.ok).length, missing = arrived < items.length;
            $('retry').hidden = !missing;
            $('more').hidden = $('moreFiles').hidden = missing;
            $('bar').hidden = true;
            if (worst === 403) return problem(T.takenTitle, T.taken);
            pill(worst === 0 ? T.off : T.ready, worst !== 0);
            $('title').textContent = worst === 0 ? T.goneTitle : missing ? T.some : arrived + ' ' + (arrived === 1 ? T.one : T.many);
            $('detail').textContent = worst === 0 ? T.gone : worst === 507 ? T.full : missing ? arrived + '/' + items.length : T.where;
        }

        for (const [button, input] of [['photos', 'pickPhotos'], ['more', 'pickPhotos'], ['files', 'pickFiles'], ['moreFiles', 'pickFiles']]) $(button).onclick = () => $(input).click();
        for (const input of ['pickPhotos', 'pickFiles']) $(input).onchange = e => { add([...e.target.files]); e.target.value = '' };
        $('retry').onclick = () => {
            for (const i of items) if (!i.ok) { i.todo = true; mark(i, 'wait') }
            $('more').hidden = $('moreFiles').hidden = false;
            run();
        };
        addEventListener('beforeunload', e => { if (sending) e.preventDefault() });
        connect();
        </script>
        </body>
        </html>
        """;
}
