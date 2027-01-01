using System;
using System.Text;
using System.Text.Json;

namespace XGrid.Testing;

internal static class TestReportHtml
{
    private const string PageStart = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>XGrid render test report</title>
        <style>
        :root { color-scheme: dark; --bg:#111418; --panel:#1b2027; --line:#2c343f; --text:#e7edf3; --muted:#93a1b1; --ok:#3ddc97; --bad:#ff6b6b; --warn:#ffc857; --accent:#7aa2ff; }
        * { box-sizing: border-box; }
        body { margin:0; padding:24px; background:var(--bg); color:var(--text); font:14px/1.45 system-ui,Segoe UI,sans-serif; }
        h1 { margin:0 0 6px; font-size:22px; }
        p { margin:6px 0; color:var(--muted); }
        .bar { display:flex; flex-wrap:wrap; gap:8px; align-items:center; margin:16px 0; }
        .chip { border:1px solid var(--line); border-radius:999px; padding:5px 12px; background:var(--panel); cursor:pointer; color:var(--text); }
        .chip.active { border-color:var(--accent); color:var(--accent); }
        input[type=search] { background:var(--panel); color:var(--text); border:1px solid var(--line); border-radius:8px; padding:7px 10px; min-width:220px; }
        .title { border:1px solid var(--line); border-radius:12px; background:var(--panel); margin:12px 0; padding:14px; }
        .title h2 { margin:0; font-size:16px; display:inline; }
        .meta { color:var(--muted); margin:4px 0 10px; word-break:break-all; }
        .badge { display:inline-block; border-radius:6px; padding:2px 8px; margin-right:8px; font-weight:600; font-size:12px; }
        .ok { background:rgba(61,220,151,.16); color:var(--ok); }
        .bad { background:rgba(255,107,107,.16); color:var(--bad); }
        .warn { background:rgba(255,200,87,.16); color:var(--warn); }
        .neutral { background:rgba(122,162,255,.16); color:var(--accent); }
        .shots { display:flex; flex-wrap:wrap; gap:12px; margin-top:10px; }
        .shot { width:min(360px,100%); }
        .shot img { width:100%; border-radius:8px; border:1px solid var(--line); display:block; background:#000; }
        .shot .cap { margin-top:4px; color:var(--muted); font-size:12px; }
        .video { width:min(640px,100%); margin-top:12px; }
        .video video { width:100%; border-radius:8px; border:1px solid var(--line); display:block; background:#000; }
        .video a { color:var(--accent); word-break:break-all; }
        .rec { margin-top:4px; color:var(--muted); font-size:12px; word-break:break-all; }
        .err { color:var(--bad); margin-top:6px; white-space:pre-wrap; }
        code { color:#cbd5e1; }
        </style>
        </head>
        <body>
        <h1>XGrid render test report</h1>
        <p id="meta"></p>
        <p id="lead">Render smoke tests check whether core-captured frames are non-black, non-boot and not the dashboard. They are not a playability rating.</p>
        <div class="bar" id="chips"></div>
        <div class="bar"><input id="search" type="search" placeholder="Filter by title, file, ID or status"></div>
        <div id="list"></div>
        <script>
        const data = 
        """;

    private const string PageEnd = """
        ;
        const list = document.getElementById('list');
        const meta = document.getElementById('meta');
        const chips = document.getElementById('chips');
        const search = document.getElementById('search');
        let filter = 'all';
        let query = '';

        function el(tag, cls, text) {
          const node = document.createElement(tag);
          if (cls) node.className = cls;
          if (text !== undefined && text !== null) node.textContent = text;
          return node;
        }

        function flattenCaptures(title) {
          const out = [];
          for (const attempt of (title.attempts || [])) {
            for (const capture of (attempt.captures || [])) out.push(capture);
          }
          return out;
        }

        function flattenRecordings(title) {
          const out = [];
          for (const attempt of (title.attempts || [])) {
            if (attempt.recording) {
              out.push(Object.assign({ attempt: attempt.attempt, kind: attempt.kind }, attempt.recording));
            }
          }
          return out;
        }

        function hasVerifiedRecording(title) {
          return flattenRecordings(title).some(recording => recording.verified && !recording.error);
        }

        function slugOf(title) {
          const captures = flattenCaptures(title);
          return captures.map(c => c.status || '').join(' ');
        }

        function badgeClass(status) {
          if (status === 'rendered' || status === 'captured' || status === 'completed' || status === 'playable') return 'ok';
          if (status === 'black' || status === 'boot' || status === 'dashboard' || status === 'no-capture' || status === 'timeout') return 'warn';
          if (status === 'core-error' || status === 'canceled' || status === 'pending' || status === 'recording-failed') return 'bad';
          return 'neutral';
        }

        function matches(title) {
          const text = (title.slug + ' ' + title.fileName + ' ' + title.titleName + ' ' + title.titleId + ' ' + title.status).toLowerCase();
          if (query && text.indexOf(query) < 0) return false;
          if (filter === 'all') return true;
          if (filter === 'passed') return title.passed;
          if (filter === 'failed') return !title.passed;
          if (filter === 'rendered') return title.status === 'rendered';
          if (filter === 'recorded') return hasVerifiedRecording(title);
          if (filter === 'no-render') return ['black','boot','dashboard','no-capture','timeout','recording-failed'].indexOf(title.status) >= 0;
          return true;
        }

        function render() {
          list.replaceChildren();
          const titles = (data.titles || []).filter(matches);
          if (titles.length === 0) {
            list.appendChild(el('p', '', 'No titles match the filter.'));
            return;
          }
          for (const title of titles) {
            const card = el('div', 'title');
            const head = el('div');
            const statusLabel = (title.passed && title.status === 'rendered' && hasVerifiedRecording(title)) ? 'playable' : title.status;
            head.appendChild(el('span', 'badge ' + badgeClass(statusLabel), statusLabel));
            head.appendChild(el('h2', '', title.titleName || title.fileName));
            card.appendChild(head);
            const id = title.titleId ? ('0x' + title.titleId.toString(16).toUpperCase().padStart(8, '0')) : 'unknown title ID';
            card.appendChild(el('div', 'meta', id + ' | ' + title.fileName + ' | ' + (title.renderer || '') + ' ' + (title.surfaceScale || 1) + 'x ' + (title.presentationFilter || '') + ' | ' + Number(title.seconds || 0).toFixed(1) + 's'));
            card.appendChild(el('div', 'meta', title.disc || ''));
            if (title.youtubeUrl) {
              const youtube = el('div', 'meta', 'YouTube: ');
              const youtubeLink = el('a', '', title.youtubeUrl);
              youtubeLink.href = title.youtubeUrl;
              youtubeLink.target = '_blank';
              youtubeLink.rel = 'noopener';
              youtube.appendChild(youtubeLink);
              card.appendChild(youtube);
            }
            if (title.error) card.appendChild(el('div', 'err', title.error));
            if (title.probeError) card.appendChild(el('div', 'err', 'probe: ' + title.probeError));
            for (const recording of flattenRecordings(title)) {
              const box = el('div', 'video');
              if (recording.path) {
                const video = el('video');
                video.controls = true;
                video.preload = 'metadata';
                video.src = recording.path;
                box.appendChild(video);
                const link = el('a', '', recording.path);
                link.href = recording.path;
                link.target = '_blank';
                link.rel = 'noopener';
                box.appendChild(link);
              }
              const details = [
                'recording',
                recording.format || '',
                recording.encoder || '',
                (recording.fps || 0) + ' fps q' + (recording.quality || 0),
                Number(recording.durationSeconds || 0).toFixed(1) + 's'
              ];
              if (recording.bytes) details.push((Number(recording.bytes) / 1048576).toFixed(1) + ' MiB');
              if (recording.coreFlavor || recording.core) {
                const coreName = recording.coreFlavor === 'xbased' ? 'Core2' : 'Primary';
                details.push('core ' + coreName + (recording.core ? ' (' + recording.core + ')' : ''));
              }
              details.push(recording.verified ? 'verified' : 'unverified');
              box.appendChild(el('div', 'rec', details.join(' | ')));
              if (recording.error) box.appendChild(el('div', 'err', recording.error));
              card.appendChild(box);
            }
            const shots = el('div', 'shots');
            for (const capture of flattenCaptures(title)) {
              if (!capture.captured || !capture.path) continue;
              const box = el('div', 'shot');
              const link = el('a');
              link.href = capture.path;
              link.target = '_blank';
              link.rel = 'noopener';
              const img = el('img');
              img.loading = 'lazy';
              img.src = capture.path;
              img.alt = capture.label;
              link.appendChild(img);
              box.appendChild(link);
              const details = [capture.label, capture.status];
              if (capture.width && capture.height) details.push(capture.width + 'x' + capture.height);
              if (capture.averageLuma !== undefined && capture.averageLuma !== null) details.push('luma ' + Number(capture.averageLuma).toFixed(1));
              if (capture.hash) details.push('hash ' + capture.hash);
              box.appendChild(el('div', 'cap', details.join(' | ')));
              shots.appendChild(box);
            }
            if (shots.childElementCount > 0) card.appendChild(shots);
            for (const attempt of (title.attempts || [])) {
              if (attempt.error) card.appendChild(el('div', 'err', 'attempt ' + attempt.attempt + ' (' + attempt.kind + '): ' + attempt.error));
            }
            list.appendChild(card);
          }
        }

        const filters = [
          ['all', 'All'], ['passed', 'Passed'], ['failed', 'Failed'],
          ['rendered', 'Rendered'], ['recorded', 'Recorded'], ['no-render', 'No render']
        ];
        for (const [key, label] of filters) {
          const button = el('button', 'chip' + (key === filter ? ' active' : ''), label);
          button.onclick = () => {
            filter = key;
            for (const child of chips.children) child.classList.remove('active');
            button.classList.add('active');
            render();
          };
          chips.appendChild(button);
        }
        search.oninput = () => { query = search.value.trim().toLowerCase(); render(); };
        const totals = data.totals || {};
        const hasRecordings = (data.titles || []).some(title => flattenRecordings(title).length > 0);
        if (hasRecordings) {
          document.title = 'XGrid gameplay proof report';
          document.querySelector('h1').textContent = 'XGrid gameplay proof report';
          document.getElementById('lead').textContent = 'Gameplay proof runs record the core picture while the console runs headlessly. A verified recording plus a rendered core screenshot makes a title playable in this table; watch the videos to judge gameplay.';
        }
        meta.textContent = 'Generated ' + (data.generatedUtc || '') + ' | scenario ' + (data.scenario || '') + ' | total ' + (totals.total || 0) + ' | passed ' + (totals.passed || 0) + ' | failed ' + (totals.failed || 0) + ' | recorded ' + (totals.recorded || 0) + ' | dashboard baseline ' + ((data.dashboard && data.dashboard.status) || 'skipped');
        render();
        </script>
        </body>
        </html>
        """;

    public static void Write(string path, TestBatchReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(report);
        string json = JsonSerializer.Serialize(report, TestReportStore.JsonOptions);
        var builder = new StringBuilder(PageStart.Length + json.Length + PageEnd.Length + 64);
        builder.Append(PageStart).Append(json).Append(PageEnd);
        TestReportStore.WriteAtomic(path, builder.ToString());
    }
}
