/* wave.form web player — Stats: the self-hosted scrobbler's charts, history, and settings. */
(() => {
  'use strict';
  const { esc, api, h, icon } = R;

  const RANGES = [['7d', '7 days'], ['30d', '30 days'], ['90d', '90 days'], ['365d', '12 months'], ['all', 'All time']];
  const RANGE_WORDS = { '7d': 'the last 7 days', '30d': 'the last 30 days', '90d': 'the last 90 days', '365d': 'the last 12 months', all: 'all time' };
  const TZ = (() => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'; } catch { return 'UTC'; } })();
  const nf = new Intl.NumberFormat();
  const num = (n) => nf.format(n || 0);

  const sourceLabel = (s) => {
    if (!s) return 'wave.form';
    const [kind, rest] = [s.split(':')[0], s.slice(s.indexOf(':') + 1)];
    switch (kind) {
      case 'resonance': return rest === 'web' || rest === s ? 'wave.form' : 'wave.form ' + rest[0].toUpperCase() + rest.slice(1); // source ids keep the old name
      case 'jellyfin': return rest;
      case 'listenbrainz': return rest && rest !== 'client' && rest !== s ? rest : 'Scrobbled by another app';
      case 'import': return { lastfm: 'Imported from Last.fm', listenbrainz: 'Imported from ListenBrainz', spotify: 'Imported from Spotify' }[rest] || 'Imported';
      default: return s;
    }
  };

  const ago = (ts) => {
    const d = Math.max(0, Date.now() / 1000 - ts);
    if (d < 60) return 'just now';
    if (d < 3600) return Math.floor(d / 60) + ' min ago';
    if (d < 86400) return Math.floor(d / 3600) + ' h ago';
    return new Date(ts * 1000).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  };
  const dayLabel = (ts) => {
    const d = new Date(ts * 1000), now = new Date();
    if (d.toDateString() === now.toDateString()) return 'Today';
    if (d.toDateString() === new Date(Date.now() - 864e5).toDateString()) return 'Yesterday';
    return d.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'short', year: d.getFullYear() === now.getFullYear() ? undefined : 'numeric' });
  };
  const hoursText = (sec) => {
    const hrs = sec / 3600;
    if (hrs < 1) return Math.round(sec / 60) + ' min';
    if (hrs < 48) return (Math.round(hrs * 10) / 10) + ' h';
    return num(Math.round(hrs)) + ' h';
  };

  // ------------------------------------------------------------------ navigation from chart entries
  const artistHref = (e) => (e.itemId ? '#/artist/' + R.normId(e.itemId) : '#/artist/name:' + encodeURIComponent(e.name));
  const albumHref = (e) => (e.itemId ? '#/album/' + R.normId(e.itemId) : '#/search?q=' + encodeURIComponent(`${e.artist || ''} ${e.name}`.trim()));

  /** Plays a scrobbled track: from the library or YouTube Music when we know it, otherwise searches for it. */
  async function playEntry(e) {
    const artists = (e.artists || (e.artist || '').split(', ')).filter(Boolean).map((name) => ({ name }));
    const title = e.title || e.name;
    if (!e.itemId && !e.videoId) return R.go('#/search?q=' + encodeURIComponent(`${artists[0]?.name || ''} ${title}`.trim()));
    const t = { source: e.videoId && !e.itemId ? 'youtube' : e.itemId ? 'local' : 'youtube', itemId: e.itemId || null, videoId: e.videoId || null, title, artists, album: e.album ? { name: e.album } : null, thumbnail: e.thumbnail, duration: e.duration };
    try {
      const [annotated] = await api('Annotate', { body: { tracks: [t] } });
      R.player.playTracks([annotated || t], 0, { type: 'stats', title: 'Your stats' });
    } catch (err) { R.fail(err); }
  }

  const art = (thumb, name, round = false) => (thumb
    ? `<img class="st-art ${round ? 'round' : ''}" loading="lazy" src="${esc(R.img(thumb))}" alt="">`
    : `<div class="st-art ph ${round ? 'round' : ''}" style="background:${R.hashColor(name)}">${icon(round ? 'artist' : 'music', 'small')}</div>`);

  // ------------------------------------------------------------------ charts

  /** One floating tooltip shared by every chart on the page. */
  function tooltip() {
    let tip = document.querySelector('.st-tip');
    if (!tip) { tip = h('<div class="st-tip" role="status"><b></b><span></span></div>'); document.body.appendChild(tip); }
    return {
      show(target, value, label) {
        tip.querySelector('b').textContent = value;
        tip.querySelector('span').textContent = label;
        tip.classList.add('on');
        const r = target.getBoundingClientRect(), tr = tip.getBoundingClientRect();
        const x = Math.min(window.innerWidth - tr.width - 8, Math.max(8, r.left + r.width / 2 - tr.width / 2));
        const bar = target.querySelector('i');
        const top = (bar ? bar.getBoundingClientRect().top : r.top) - tr.height - 8;
        tip.style.transform = `translate(${x}px, ${Math.max(8, top)}px)`;
      },
      hide() { tip.classList.remove('on'); },
    };
  }

  // The tooltip lives on <body>, so it must not outlive the page it belongs to.
  window.addEventListener('hashchange', () => document.querySelector('.st-tip')?.classList.remove('on'));

  const niceMax = (m) => {
    if (m <= 4) return 4;
    const p = 10 ** Math.floor(Math.log10(m));
    for (const s of [1, 2, 2.5, 5, 10]) if (s * p >= m) return s * p;
    return 10 * p;
  };

  /**
   * A single-series column chart: thin columns in the accent colour from one baseline, 2px gaps, a few recessive
   * gridlines, per-column tooltip on hover and focus, and a table view that holds every value.
   */
  function columnChart({ points, label, ticks, caption }) {
    const max = niceMax(Math.max(...points.map((p) => p.value), 0));
    const el = h(`<figure class="st-chart"><figcaption class="row"><h2 class="grow">${esc(caption)}</h2><button class="pill small st-table-btn" aria-pressed="false">Table</button></figcaption>
      <div class="st-plot"><div class="st-grid">${[max, max / 2, 0].map((g) => `<div><span>${num(g)}</span></div>`).join('')}</div><div class="st-cols" role="list"></div></div>
      <div class="st-ticks"></div><div class="st-tablewrap hidden"></div></figure>`);
    const cols = el.querySelector('.st-cols');
    const tip = tooltip();
    points.forEach((p, i) => {
      const c = h(`<div class="st-col" role="listitem" tabindex="0"><i style="height:${max ? (p.value / max) * 100 : 0}%"></i></div>`);
      c.setAttribute('aria-label', `${label(p, i)}: ${num(p.value)}`);
      if (!p.value) c.classList.add('zero');
      const show = () => tip.show(c, num(p.value), label(p, i));
      c.addEventListener('pointerenter', show);
      c.addEventListener('focus', show);
      c.addEventListener('pointerleave', tip.hide);
      c.addEventListener('blur', tip.hide);
      cols.appendChild(c);
    });
    const tickEl = el.querySelector('.st-ticks');
    for (const [i, text] of ticks) {
      const t = h(`<span>${esc(text)}</span>`);
      t.style.left = `${((i + 0.5) / points.length) * 100}%`;
      tickEl.appendChild(t);
    }
    const btn = el.querySelector('.st-table-btn');
    btn.onclick = () => {
      const wrap = el.querySelector('.st-tablewrap');
      const on = wrap.classList.toggle('hidden') === false;
      btn.setAttribute('aria-pressed', String(on));
      btn.classList.toggle('active', on);
      el.querySelector('.st-plot').classList.toggle('hidden', on);
      tickEl.classList.toggle('hidden', on);
      if (on && !wrap.firstChild) {
        const table = h('<table class="st-table"><thead><tr><th></th><th>Scrobbles</th></tr></thead><tbody></tbody></table>');
        const body = table.querySelector('tbody');
        points.forEach((p, i) => {
          const tr = document.createElement('tr');
          const a = document.createElement('td'); a.textContent = label(p, i);
          const b = document.createElement('td'); b.textContent = num(p.value);
          tr.append(a, b); body.appendChild(tr);
        });
        wrap.appendChild(table);
      }
    };
    return el;
  }

  function seriesChart(stats) {
    const unit = stats.bucket;
    const fmt = unit === 'month' ? { month: 'short', year: 'numeric' } : { day: 'numeric', month: 'short' };
    const points = stats.series.map(([t, v]) => ({ t, value: v }));
    const label = (p) => {
      const d = new Date(p.t * 1000);
      if (unit === 'week') return 'Week of ' + d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' });
      if (unit === 'month') return d.toLocaleDateString(undefined, { month: 'long', year: 'numeric' });
      return d.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' });
    };
    const n = points.length;
    const tickIdx = n <= 1 ? [0] : [0, Math.round((n - 1) / 2), n - 1];
    const ticks = [...new Set(tickIdx)].map((i) => [i, new Date(points[i].t * 1000).toLocaleDateString(undefined, fmt)]);
    return columnChart({ points, label, ticks, caption: `Scrobbles per ${unit}` });
  }

  function hoursChart(stats) {
    const hourName = (hr) => new Date(2020, 0, 1, hr).toLocaleTimeString(undefined, { hour: 'numeric' });
    const points = stats.hours.map((v) => ({ value: v }));
    return columnChart({
      points,
      label: (p, i) => `${hourName(i)}–${hourName((i + 1) % 24)}`,
      ticks: [0, 6, 12, 18].map((i) => [i, hourName(i)]),
      caption: 'When you listen',
    });
  }

  // ------------------------------------------------------------------ top lists

  function rankedList(kind, entries, range) {
    const top = entries[0]?.count || 1;
    const list = h('<ol class="st-rank"></ol>');
    entries.forEach((e, i) => {
      const href = kind === 'artists' ? artistHref(e) : kind === 'albums' ? albumHref(e) : null;
      const li = h(`<li tabindex="0"><span class="n">${i + 1}</span>${art(e.thumbnail, e.name, kind === 'artists')}
        <div class="grow"><div class="t">${esc(e.name)}</div>${e.artist ? `<div class="s">${esc(e.artist)}</div>` : ''}
        <div class="st-meter"><i style="width:${(e.count / top) * 100}%"></i></div></div><span class="c">${num(e.count)}</span></li>`);
      li.setAttribute('aria-label', `${i + 1}. ${e.name}${e.artist ? ' by ' + e.artist : ''}, ${num(e.count)} scrobbles`);
      const open = () => (href ? R.go(href) : playEntry(e));
      li.onclick = open;
      li.onkeydown = (ev) => { if (ev.key === 'Enter') open(); };
      list.appendChild(li);
    });
    return list;
  }

  function topSection(kind, title, entries, range) {
    const sec = h(`<section class="st-top"><h2 class="section"><span class="grow">${esc(title)}</span>${entries.length >= 10 ? `<a class="see-all" href="#/stats/top/${kind}?range=${range}">See all</a>` : ''}</h2></section>`);
    if (!entries.length) sec.appendChild(h('<p class="muted">Nothing yet.</p>'));
    else sec.appendChild(rankedList(kind, entries, range));
    return sec;
  }

  const tabsBar = (tab, range) => h(`<div class="tabs">${[['overview', 'Overview'], ['scrobbles', 'Scrobbles'], ['settings', 'Scrobbling settings']]
    .map(([k, l]) => `<a class="pill ${k === tab ? 'active' : ''}" href="#/stats?tab=${k}${k === 'overview' ? '&range=' + range : ''}">${l}</a>`).join('')}</div>`);

  const rangeChips = (base, range) => h(`<div class="chips st-ranges" role="group" aria-label="Period">${RANGES
    .map(([k, l]) => `<a class="pill ${k === range ? 'active' : ''}" href="${base}${base.includes('?') ? '&' : '?'}range=${k}">${l}</a>`).join('')}</div>`);

  function nowPlayingEl(np) {
    if (!np) return null;
    const t = np.track;
    const el = h(`<div class="st-now"><div class="eq" aria-hidden="true"><i></i><i></i><i></i></div>${art(t.thumbnail, t.title)}
      <div class="grow"><div class="k">Listening now · ${esc(sourceLabel(t.source))}</div><div class="t">${esc(t.title)}</div><div class="s">${esc((t.artists || []).join(', '))}</div></div></div>`);
    return el;
  }

  // ------------------------------------------------------------------ pages

  R.route('/stats', async (v, p, q) => {
    const tab = q.get('tab') || 'overview';
    const range = RANGES.some(([k]) => k === q.get('range')) ? q.get('range') : '30d';
    const head = h(`<div class="st-head"><h1>Your stats</h1><p class="muted">wave.form scrobbles every song you play — here, in its apps and in your other Jellyfin apps. Everything stays on this server.</p></div>`);
    if (tab === 'scrobbles') return scrobblesTab(v, head, range);
    if (tab === 'settings') return settingsTab(v, head, range);

    const [stats, recent] = await Promise.all([api(`Scrobbles/Stats?range=${range}&tz=${encodeURIComponent(TZ)}`), api('Scrobbles/Recent?limit=1')]);
    v.innerHTML = '';
    v.append(head, tabsBar(tab, range), rangeChips('#/stats?tab=overview', range));
    const np = nowPlayingEl(recent.nowPlaying);
    if (np) v.appendChild(np);

    if (!stats.total) {
      v.appendChild(h(`<div class="empty"><h3>No scrobbles ${range === 'all' ? 'yet' : 'in ' + esc(RANGE_WORDS[range])}</h3><p>Play some music and it shows up here. You can also bring your history over from Last.fm, ListenBrainz or Spotify.</p><a class="btn" href="#/stats?tab=settings">Import history</a></div>`));
      return;
    }

    let delta = '';
    if (stats.previousTotal != null && stats.previousTotal > 0) {
      const pct = Math.round(((stats.total - stats.previousTotal) / stats.previousTotal) * 100);
      delta = `<div class="d">${pct >= 0 ? '+' : '−'}${Math.abs(pct)}% vs the ${esc(RANGE_WORDS[range].replace('the last', 'previous').replace('all time', ''))}</div>`;
    }
    const tiles = h(`<div class="st-tiles">
      <div class="st-tile hero"><div class="l">Scrobbles</div><div class="v">${num(stats.total)}</div>${delta}</div>
      <div class="st-tile"><div class="l">Listening time</div><div class="v">${hoursText(stats.seconds)}</div><div class="d">approximate</div></div>
      <div class="st-tile"><div class="l">Artists</div><div class="v">${num(stats.artists)}</div></div>
      <div class="st-tile"><div class="l">Albums</div><div class="v">${num(stats.albums)}</div></div>
      <div class="st-tile"><div class="l">Tracks</div><div class="v">${num(stats.tracks)}</div></div></div>`);
    v.appendChild(tiles);
    v.appendChild(seriesChart(stats));

    const grid = h('<div class="st-cols3"></div>');
    grid.append(topSection('artists', 'Top artists', stats.topArtists, range), topSection('albums', 'Top albums', stats.topAlbums, range), topSection('tracks', 'Top tracks', stats.topTracks, range));
    v.appendChild(grid);
    v.appendChild(hoursChart(stats));
    if (stats.firstScrobble) {
      v.appendChild(h(`<p class="muted st-foot">Scrobbling since ${esc(new Date(stats.firstScrobble * 1000).toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' }))}.</p>`));
    }
  });

  R.route('/stats/top/:kind', async (v, p, q) => {
    const kind = ['artists', 'albums', 'tracks'].includes(p.kind) ? p.kind : 'artists';
    const range = RANGES.some(([k]) => k === q.get('range')) ? q.get('range') : '30d';
    const title = { artists: 'Top artists', albums: 'Top albums', tracks: 'Top tracks' }[kind];
    let offset = 0;
    const entries = [];
    v.innerHTML = '';
    v.append(h(`<div class="st-head"><a class="muted st-back" href="#/stats?range=${range}">${icon('left', 'small')} Your stats</a><h1>${title}</h1><p class="muted">${esc(RANGE_WORDS[range][0].toUpperCase() + RANGE_WORDS[range].slice(1))}</p></div>`), rangeChips(`#/stats/top/${kind}`, range));
    const holder = h('<div></div>');
    const more = h('<button class="btn small st-more hidden">Show more</button>');
    v.append(holder, more);
    const load = async () => {
      more.disabled = true;
      const page = await api(`Scrobbles/Top/${kind}?range=${range}&limit=100&offset=${offset}`);
      offset += page.length;
      entries.push(...page);
      holder.innerHTML = '';
      holder.appendChild(entries.length ? rankedList(kind, entries, range) : h('<p class="muted">Nothing yet.</p>'));
      more.classList.toggle('hidden', page.length < 100);
      more.disabled = false;
    };
    more.onclick = () => load().catch(R.fail);
    await load();
  });

  async function scrobblesTab(v, head, range) {
    const first = await api('Scrobbles/Recent?limit=100');
    v.innerHTML = '';
    v.append(head, tabsBar('scrobbles', range));
    const np = nowPlayingEl(first.nowPlaying);
    if (np) v.appendChild(np);
    if (!first.scrobbles.length) {
      v.appendChild(h('<div class="empty"><h3>No scrobbles yet</h3><p>Songs you listen to for at least half their length (or four minutes) are scrobbled.</p></div>'));
      return;
    }
    const list = h('<div class="st-log"></div>');
    const more = h('<button class="btn small st-more">Show more</button>');
    v.append(list, more);
    let lastDay = null, before = null;
    const add = (items) => {
      for (const s of items) {
        const day = dayLabel(s.playedAt);
        if (day !== lastDay) { list.appendChild(h(`<h2 class="section">${esc(day)}</h2>`)); lastDay = day; }
        const row = h(`<div class="st-row" tabindex="0">${art(s.thumbnail, s.title)}<div class="grow"><div class="t">${esc(s.title)}</div><div class="s">${esc(s.artists.join(', '))}${s.album ? ' · ' + esc(s.album) : ''}</div></div>
          <span class="src">${esc(sourceLabel(s.source))}</span><span class="when">${esc(ago(s.playedAt))}</span><button class="icon-btn small" title="Delete scrobble" aria-label="Delete scrobble">${icon('trash', 'small')}</button></div>`);
        row.onclick = (e) => { if (!e.target.closest('button')) playEntry(s); };
        row.onkeydown = (e) => { if (e.key === 'Enter' && e.target === row) playEntry(s); };
        row.querySelector('button').onclick = async () => {
          try { await api('Scrobbles/' + s.id, { method: 'DELETE' }); row.remove(); R.toast('Scrobble deleted'); } catch (err) { R.fail(err); }
        };
        list.appendChild(row);
        before = s.playedAt;
      }
    };
    add(first.scrobbles);
    more.classList.toggle('hidden', first.scrobbles.length < 100);
    more.onclick = async () => {
      more.disabled = true;
      try {
        const page = await api(`Scrobbles/Recent?limit=100&before=${before}`);
        add(page.scrobbles);
        more.classList.toggle('hidden', page.scrobbles.length < 100);
      } catch (err) { R.fail(err); }
      more.disabled = false;
    };
  }

  async function settingsTab(v, head, range) {
    const s = await api('Scrobbles/Settings');
    const endpoint = R.server.replace(/\/$/, '') + '/' + s.listenBrainzPath;
    v.innerHTML = '';
    v.append(head, tabsBar('settings', range));
    const box = h(`<div class="st-settings">
      <div class="box"><h2>Recording</h2>
        <label class="check"><input type="checkbox" id="st-paused"> Private session — don't record anything I play</label>
        <label class="check"><input type="checkbox" id="st-jf"> Also record what I play in other Jellyfin apps (Jellyfin Web, Finamp, Symfonium, …)</label>
        <p class="muted small">A song counts once you've played half of it or four minutes, whichever comes first. Songs under 30 seconds don't count.</p></div>
      <div class="box"><h2>Scrobble from other players</h2>
        <p class="muted small">Players that support ListenBrainz (Pano Scrobbler, Web Scrobbler, multi-scrobbler, Navidrome and others) can scrobble into wave.form. Choose ListenBrainz, set a custom server address, and use your token.</p>
        <div class="field"><label for="st-url">Server address</label><div class="row"><input id="st-url" class="input grow" readonly><button class="btn small" data-copy="st-url">${icon('copy', 'small')} Copy</button></div></div>
        <div class="field"><label for="st-token">Your token</label><div class="row"><input id="st-token" class="input grow" readonly type="password"><button class="btn small" id="st-show">Show</button><button class="btn small" data-copy="st-token">${icon('copy', 'small')} Copy</button><button class="btn small" id="st-renew">${icon('refresh', 'small')} New token</button></div></div>
        <p class="muted small">Keep the token private: anyone with it can add scrobbles to your history.</p></div>
      <div class="box"><h2>Import history</h2>
        <p class="muted small">Bring your past listening over. Supported: a Last.fm CSV export, a ListenBrainz export (ZIP or JSON), your Spotify data download (ZIP, or the streaming history JSON files), and exports from wave.form (or Resonance, its old name). Listens already here are skipped. The file is read on this server only.</p>
        <div class="row"><input type="file" id="st-file" accept=".csv,.json,.jsonl,.zip"><button class="btn primary small" id="st-import">${icon('upload', 'small')} Import</button><span class="muted" id="st-import-status" role="status"></span></div></div>
      <div class="box"><h2>Your data</h2>
        <div class="row"><button class="btn small" id="st-export">${icon('download', 'small')} Export all scrobbles</button><button class="btn small danger" id="st-wipe">${icon('trash', 'small')} Delete all scrobbles</button></div></div>
    </div>`);
    v.appendChild(box);
    const $ = (id) => box.querySelector('#' + id);
    $('st-url').value = endpoint;
    $('st-token').value = s.token;
    $('st-paused').checked = s.paused;
    $('st-jf').checked = s.recordJellyfinClients;
    const save = async () => {
      try {
        await api('Scrobbles/Settings', { method: 'PUT', body: { paused: $('st-paused').checked, recordJellyfinClients: $('st-jf').checked } });
        R.toast($('st-paused').checked ? 'Private session on' : 'Saved');
      } catch (err) { R.fail(err); }
    };
    $('st-paused').onchange = save;
    $('st-jf').onchange = save;
    $('st-show').onclick = (e) => { const t = $('st-token'); t.type = t.type === 'password' ? 'text' : 'password'; e.currentTarget.textContent = t.type === 'password' ? 'Show' : 'Hide'; };
    box.querySelectorAll('[data-copy]').forEach((b) => {
      b.onclick = async () => {
        const value = $(b.dataset.copy).value;
        try { await navigator.clipboard.writeText(value); R.toast('Copied'); } catch { const i = $(b.dataset.copy); i.type = 'text'; i.select(); R.toast('Press Ctrl+C to copy'); }
      };
    });
    $('st-renew').onclick = async () => {
      if (!(await R.confirm('Make a new token?', 'Players using the current token stop scrobbling until you give them the new one.', 'New token'))) return;
      try { $('st-token').value = (await api('Scrobbles/Token', { method: 'POST' })).token; R.toast('New token made'); } catch (err) { R.fail(err); }
    };
    $('st-import').onclick = async (e) => {
      const f = $('st-file').files[0];
      if (!f) return R.toast('Choose a file first', 'err');
      const btn = e.currentTarget, status = $('st-import-status');
      btn.disabled = true;
      status.innerHTML = '<span class="spinner small"></span> Importing…';
      try {
        const fd = new FormData();
        fd.append('file', f);
        const r = await api('Scrobbles/Import', { body: fd });
        status.textContent = `Added ${num(r.added)} scrobbles${r.duplicates ? `, skipped ${num(r.duplicates)} already here` : ''}.`;
      } catch (err) { status.textContent = ''; R.fail(err); }
      btn.disabled = false;
    };
    $('st-export').onclick = async (e) => {
      const btn = e.currentTarget;
      btn.disabled = true;
      try {
        const res = await api('Scrobbles/Export', { raw: true });
        const blob = await res.blob();
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = (res.headers.get('content-disposition') || '').match(/filename="([^"]+)"/)?.[1] || 'resonance-scrobbles.jsonl';
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      } catch (err) { R.fail(err); }
      btn.disabled = false;
    };
    $('st-wipe').onclick = async () => {
      if (!(await R.confirm('Delete all scrobbles?', 'Your whole listening history and stats are removed from this server. Export them first if you might want them back.', 'Delete all'))) return;
      try { const r = await api('Scrobbles?confirm=delete-all', { method: 'DELETE' }); R.toast(`Deleted ${num(r.deleted)} scrobbles`); } catch (err) { R.fail(err); }
    };
  }
})();
