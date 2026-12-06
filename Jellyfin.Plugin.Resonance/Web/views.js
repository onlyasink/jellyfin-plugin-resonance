/* Resonance web player — pages. */
(() => {
  'use strict';
  const { esc, api, h, icon } = R;
  const $ = R.$, $$ = R.$$;

  // ------------------------------------------------------------------ shared building blocks
  function header({ kind, title, cover, round = false, desc, sub, placeholder = 'music', color }) {
    const coverHtml = cover
      ? `<img class="cover ${round ? 'round' : ''}" src="${esc(R.img(cover))}" alt="">`
      : `<div class="cover ph ${round ? 'round' : ''}" style="display:flex;background:${color || R.hashColor(title)}">${icon(placeholder)}</div>`;
    const el = h(`<div class="page-header">${coverHtml}<div class="meta"><div class="kind">${esc(kind)}</div><h1>${esc(title)}</h1>${desc ? `<div class="desc">${esc(desc)}</div>` : ''}<div class="sub">${sub || ''}</div></div></div>`);
    if (color) R.headerColor(el, color); else R.tint(cover || title, el);
    return el;
  }

  function actionBar(buttons) {
    const bar = h('<div class="action-bar"></div>');
    for (const b of buttons) {
      if (!b) continue;
      let el;
      if (b.big) el = h(`<button class="big-play" title="${esc(b.title)}">${icon(b.icon)}</button>`);
      else if (b.text) el = h(`<button class="btn ${b.cls || ''}">${b.icon ? icon(b.icon, 'small') : ''}${esc(b.text)}</button>`);
      else el = h(`<button class="icon-btn ${b.on ? 'on liked' : ''}" title="${esc(b.title)}">${icon(b.icon)}</button>`);
      el.addEventListener('click', async (e) => {
        try { await b.action(e, el); } catch (err) { R.fail(err); }
      });
      bar.appendChild(el);
    }
    return bar;
  }

  const trackSummary = (tracks) => {
    const dur = tracks.reduce((a, t) => a + (t.duration || 0), 0);
    return `${R.plural(tracks.length, 'song')}${dur ? ', ' + R.fmtLong(dur) : ''}`;
  };
  const artistLinks = (artists) => (artists || []).map((a) => {
    const href = a.itemId ? '#/artist/' + R.normId(a.itemId) : a.id ? '#/artist/' + encodeURIComponent(a.id) : '#/artist/name:' + encodeURIComponent(a.name);
    return `<a href="${href}">${esc(a.name)}</a>`;
  }).join(', ');
  const shuffle = (arr) => {
    const a = arr.slice();
    for (let i = a.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [a[i], a[j]] = [a[j], a[i]]; }
    return a;
  };
  const playAll = (tracks, ctx, shuffled = false) => {
    if (!tracks.length) return R.toast('Nothing to play');
    if (shuffled && !R.player.shuffle) R.player.toggleShuffle();
    R.player.playTracks(shuffled ? shuffle(tracks) : tracks, 0, ctx);
  };
  const empty = (title, text, btn) => h(`<div class="empty"><h3>${esc(title)}</h3><p>${esc(text || '')}</p>${btn || ''}</div>`);

  // ------------------------------------------------------------------ home
  R.route('/home', async (v) => {
    const shelves = await api('Home');
    v.innerHTML = '';
    if (!shelves.length) {
      v.appendChild(empty('Welcome to Resonance', 'Search for music to get started — your mixes and recommendations will appear as you listen.', '<a class="btn white" href="#/search">Search</a>'));
      return;
    }
    shelves.forEach((s, i) => {
      const el = R.shelfEl(s);
      if (i === 0 && s.layout === 'quick') el.querySelector('h2').style.marginTop = '16px';
      v.appendChild(el);
    });
  });
  R.route('/', async () => R.go('#/home'));

  // ------------------------------------------------------------------ search
  let moodsCache = null;
  R.route('/search', async (v, p, q) => {
    const query = q.get('q') || '';
    const filter = q.get('filter') || '';
    const input = $('#search-input');
    if (input.value.trim() !== query && document.activeElement !== input) input.value = query;
    v.innerHTML = '';
    if (!query) {
      const recent = await api('Search/Recent').catch(() => []);
      if (recent.length) {
        const sec = h('<section><h2 class="section">Recent searches <a class="more" href="javascript:void 0">Clear</a></h2><div class="chips"></div></section>');
        recent.forEach((r) => sec.querySelector('.chips').appendChild(h(`<a class="pill" href="#/search?q=${encodeURIComponent(r)}">${esc(r)}</a>`)));
        sec.querySelector('.more').onclick = async () => { await api('Search/Recent', { method: 'DELETE' }); sec.remove(); };
        v.appendChild(sec);
      }
      v.appendChild(h('<h2 class="section">Browse all</h2>'));
      const grid = h('<div class="grid"></div>');
      grid.appendChild(R.cardEl({ type: 'category', title: 'Charts', color: '#8d67ab', params: '' }));
      grid.lastChild.setAttribute('href', '#/charts');
      grid.appendChild(R.cardEl({ type: 'category', title: 'New releases', color: '#e8115b' }));
      grid.lastChild.setAttribute('href', '#/new');
      v.appendChild(grid);
      try {
        moodsCache ||= await api('Moods');
        moodsCache.forEach((s) => {
          if (!s.items.length) return;
          v.appendChild(h(`<h2 class="section" style="font-size:18px">${esc(s.title)}</h2>`));
          const g = h('<div class="grid"></div>');
          s.items.forEach((c) => g.appendChild(R.cardEl(c)));
          v.appendChild(g);
        });
      } catch (e) { console.warn(e); }
      return;
    }

    const chips = h('<div class="chips" style="margin-top:12px"></div>');
    [['', 'All'], ['songs', 'Songs'], ['videos', 'Videos'], ['albums', 'Albums'], ['artists', 'Artists'], ['playlists', 'Playlists'], ['local', 'Your library']].forEach(([f, label]) => {
      chips.appendChild(h(`<a class="pill ${f === filter ? 'active' : ''}" href="#/search?q=${encodeURIComponent(query)}${f ? '&filter=' + f : ''}">${label}</a>`));
    });
    v.appendChild(chips);
    const body = h('<div><div class="loading"><div class="spinner"></div></div></div>');
    v.appendChild(body);
    const res = await api(`Search?q=${encodeURIComponent(query)}${filter ? '&filter=' + filter : ''}`);
    body.innerHTML = '';

    if (Array.isArray(res)) {
      // filtered: list of shelves
      if (!res.length || res.every((s) => !s.items.length)) { body.appendChild(empty(`No results found for "${query}"`, 'Check the spelling, or try different keywords.')); return; }
      res.forEach((s) => body.appendChild(R.shelfEl({ ...s, title: s.title || '' }, { grid: true })));
      return;
    }

    const anyRemote = res.top || res.songs.length || res.albums.length || res.artists.length || res.playlists.length || res.videos.length;
    const anyLocal = res.localTracks.length || res.localAlbums.length || res.localArtists.length || res.localPlaylists.length;
    if (!anyRemote && !anyLocal) { body.appendChild(empty(`No results found for "${query}"`, 'Check the spelling, or try different keywords.')); return; }

    if (filter !== 'local' && (res.top || res.songs.length)) {
      const top = h('<div class="search-top"></div>');
      if (res.top) {
        const c = res.top;
        const tr = h(`<div><h2 class="section">Top result</h2><div class="top-result ${c.type === 'artist' ? 'artist' : ''}"><img src="${esc(R.img(c.thumbnail))}" alt=""><div class="t">${esc(c.title)}</div><div class="muted"><span class="pill" style="background:#121212;font-size:12px;margin-right:6px">${esc(c.type === 'song' ? 'Song' : c.type === 'video' ? 'Video' : c.type[0].toUpperCase() + c.type.slice(1))}</span>${esc(c.subtitle || '')}</div><button class="fab">${icon('play')}</button></div></div>`);
        tr.querySelector('.top-result').onclick = (e) => {
          if (e.target.closest('.fab') || c.track) return R.playCard(c);
          R.go(R.cardHref(c));
        };
        tr.querySelector('.top-result').oncontextmenu = (e) => { e.preventDefault(); c.track ? R.trackMenu(e, c.track) : R.cardMenu(e, c); };
        top.appendChild(tr);
      }
      if (res.songs.length) {
        const songs = h('<div><h2 class="section">Songs <a class="more" href="#/search?q=' + encodeURIComponent(query) + '&filter=songs">Show all</a></h2></div>');
        songs.appendChild(R.trackList(res.songs.slice(0, 5), { album: false, header: false, numbers: false, context: { type: 'search', title: `"${query}"` } }));
        top.appendChild(songs);
      }
      body.appendChild(top);
    }
    if (res.localTracks.length) {
      body.appendChild(h('<h2 class="section">In your library</h2>'));
      body.appendChild(R.trackList(res.localTracks.slice(0, filter === 'local' ? 200 : 8), { header: false, context: { type: 'search', title: `"${query}" in your library` } }));
    }
    const shelf = (title, items) => items.length && body.appendChild(R.shelfEl({ title, items, moreId: null, layout: 'cards' }));
    shelf('Artists', res.artists);
    shelf('Albums', res.albums);
    shelf('Playlists', res.playlists);
    if (res.videos.length) {
      body.appendChild(h('<h2 class="section">Videos</h2>'));
      body.appendChild(R.trackList(res.videos.slice(0, 5), { album: false, header: false, numbers: false }));
    }
    shelf('Your artists', res.localArtists);
    shelf('Your albums', res.localAlbums);
    shelf('Your playlists', res.localPlaylists);
  });

  // ------------------------------------------------------------------ explore / charts / moods / browse
  const shelvesPage = (endpoint, title) => async (v, p, q) => {
    const url = typeof endpoint === 'function' ? endpoint(p, q) : endpoint;
    const shelves = await api(url);
    v.innerHTML = '';
    const t = typeof title === 'function' ? title(p, q) : title;
    if (t) v.appendChild(h(`<h1 style="font-size:32px;margin:16px 0 0">${esc(t)}</h1>`));
    if (!shelves.length) { v.appendChild(empty('Nothing here', 'YouTube Music returned no content.')); return; }
    shelves.forEach((s) => v.appendChild(R.shelfEl(s, { grid: shelves.length === 1 })));
  };
  R.route('/explore', async (v) => {
    v.innerHTML = '';
    const nav = h(`<div class="chips" style="margin-top:16px"><a class="pill" href="#/new">${icon('graph', 'small')} New releases</a><a class="pill" href="#/charts">Charts</a><a class="pill" href="#/search">Moods &amp; genres</a></div>`);
    v.appendChild(nav);
    const shelves = await api('Explore');
    shelves.forEach((s) => v.appendChild(R.shelfEl(s)));
  });
  R.route('/new', shelvesPage('NewReleases', 'New releases'));
  R.route('/charts', async (v, p, q) => {
    const country = q.get('country') || '';
    const shelves = await api('Charts' + (country ? '?country=' + country : ''));
    v.innerHTML = '';
    const head = h(`<div class="row" style="margin-top:16px"><h1 style="font-size:32px;margin:0" class="grow">Charts</h1><select class="input" style="width:auto">${['', 'ZZ', 'US', 'GB', 'CA', 'AU', 'DE', 'FR', 'NL', 'SE', 'NO', 'ES', 'IT', 'BR', 'MX', 'JP', 'KR', 'IN'].map((c) => `<option value="${c}" ${c === country ? 'selected' : ''}>${c === '' ? 'Default region' : c === 'ZZ' ? 'Global' : c}</option>`).join('')}</select></div>`);
    head.querySelector('select').onchange = (e) => R.go('#/charts' + (e.target.value ? '?country=' + e.target.value : ''));
    v.appendChild(head);
    shelves.forEach((s) => v.appendChild(R.shelfEl(s)));
  });
  R.route('/mood', shelvesPage((p, q) => 'Moods/Playlists?params=' + encodeURIComponent(q.get('params') || ''), (p, q) => q.get('title')));
  R.route('/browse/:id', shelvesPage((p, q) => 'Browse/' + encodeURIComponent(p.id) + (q.get('params') ? '?params=' + encodeURIComponent(q.get('params')) : ''), null));

  // ------------------------------------------------------------------ album
  R.route('/album/:id', async (v, p) => {
    const a = await api('Album/' + encodeURIComponent(p.id));
    v.innerHTML = '';
    const ctx = { type: 'album', id: p.id, title: a.title };
    const sub = `${artistLinks(a.artists)}${a.year ? ' • ' + a.year : ''} • ${trackSummary(a.tracks)}`;
    v.appendChild(header({ kind: a.type || 'Album', title: a.title, cover: a.thumbnail, desc: a.description, sub, placeholder: 'album' }));
    const local = a.source === 'local';
    v.appendChild(actionBar([
      { big: true, icon: 'play', title: 'Play', action: () => playAll(a.tracks, ctx) },
      { icon: 'shuffle', title: 'Shuffle', action: () => playAll(a.tracks, ctx, true) },
      !local ? { icon: a.saved ? 'saved' : 'save', on: a.saved, title: a.saved ? 'Remove from library' : 'Save to library', action: async (e, el) => {
        if (a.saved) await api('Library/Albums/' + encodeURIComponent(a.id), { method: 'DELETE' });
        else await api('Library/Albums/' + encodeURIComponent(a.id), { method: 'POST' });
        a.saved = !a.saved;
        el.classList.toggle('on', a.saved); el.classList.toggle('liked', a.saved);
        R.setIcon(el, a.saved ? 'saved' : 'save');
        R.toast(a.saved ? 'Saved to your library' : 'Removed from your library');
      } } : null,
      { icon: 'radio', title: 'Start radio', action: () => R.startRadio({ type: 'album', id: local ? R.normId(a.itemId) : a.id, name: a.title }) },
      !local && R.state.me?.canDownload ? { icon: 'download', title: 'Download album to library', action: () => R.download(a.tracks) } : null,
      { icon: 'more', title: 'More', action: (e) => R.menu(e.currentTarget, [
        { label: 'Add to queue', icon: 'queue', action: () => { R.player.addToQueue(a.tracks); R.toast('Added to queue'); } },
        { label: 'Add to playlist', icon: 'playlistAdd', keepOpen: true, action: (ev) => R.addToPlaylist(ev, a.tracks) },
        { label: 'Save as new playlist', icon: 'plus', action: async () => { const pl = await api('Playlists', { body: { name: a.title, tracks: a.tracks } }); R.toast('Created ' + pl.title, 'ok'); R.refreshPlaylists(); } },
        !local ? { label: 'Like all songs', icon: 'heart', action: async () => { for (const t of a.tracks.filter((x) => !x.liked)) { await api('Library/Like', { body: { track: t, liked: true } }); t.liked = true; } R.toast('Added to Liked Songs', 'ok'); R.render(); } } : null,
      ]) },
    ]));
    v.appendChild(R.trackList(a.tracks, { album: false, thumbs: !local && a.tracks.some((t) => t.thumbnail && t.thumbnail !== a.thumbnail), context: ctx, useTrackNumbers: true }));
    if (a.related?.length) v.appendChild(R.shelfEl({ title: local ? 'More from your library' : 'You might also like', items: a.related }));
  });

  // ------------------------------------------------------------------ artist
  R.route('/artist/:id', async (v, p) => {
    const a = await api('Artist/' + encodeURIComponent(p.id));
    v.innerHTML = '';
    const ctx = { type: 'artist', id: a.id || a.itemId, title: a.name };
    v.appendChild(header({ kind: 'Artist', title: a.name, cover: a.thumbnail, round: true, sub: a.subscribers ? esc(a.subscribers) : '', placeholder: 'artist' }));
    const follow = async (e, el) => {
      if (a.following) {
        await api('Library/Artists/' + encodeURIComponent(a.id || R.normId(a.itemId) || a.name), { method: 'DELETE' });
      } else {
        await api('Library/Artists', { body: { id: a.id, itemId: a.itemId, name: a.name, thumbnail: a.thumbnail } });
      }
      a.following = !a.following;
      el.textContent = a.following ? 'Following' : 'Follow';
    };
    const top = a.topSongs.length ? a.topSongs : a.localTracks;
    v.appendChild(actionBar([
      { big: true, icon: 'play', title: 'Play', action: () => playAll(top, ctx) },
      { icon: 'shuffle', title: 'Shuffle', action: async () => {
        if (a.songsPlaylistId) {
          const pl = await api('Remote/Playlist/' + encodeURIComponent(a.songsPlaylistId));
          return playAll(pl.tracks.length ? pl.tracks : top, ctx, true);
        }
        playAll([...top, ...a.localTracks], ctx, true);
      } },
      { text: a.following ? 'Following' : 'Follow', cls: 'small', action: follow },
      { icon: 'radio', title: 'Artist radio', action: () => R.startRadio({ type: 'artist', id: a.id, name: a.name }) },
      { icon: 'more', title: 'More', action: (e) => R.menu(e.currentTarget, [
        a.songsPlaylistId ? { label: 'Save all songs as playlist', icon: 'playlistAdd', action: async () => { const pl = await api('Playlists', { body: { name: 'This Is ' + a.name, fromRemote: a.songsPlaylistId } }); R.toast('Created ' + pl.title, 'ok'); R.refreshPlaylists(); } } : null,
        { label: 'Open artist mix', icon: 'mix', action: () => R.go('#/mix/' + encodeURIComponent('artist:' + (a.id || a.name))) },
      ]) },
    ]));
    if (top.length) {
      v.appendChild(h('<h2 class="section">Popular</h2>'));
      const list = R.trackList(top.slice(0, 10), { header: false, context: ctx });
      v.appendChild(list);
    }
    if (a.localTracks.length && a.topSongs.length) {
      v.appendChild(h(`<h2 class="section">In your library <span class="muted" style="font-size:14px;font-weight:500">${R.plural(a.localTracks.length, 'song')}</span></h2>`));
      const shown = a.localTracks.slice(0, 5);
      const list = R.trackList(shown, { header: false, context: { ...ctx, title: a.name + ' (library)' } });
      v.appendChild(list);
      if (a.localTracks.length > 5) {
        const more = h('<button class="pill" style="margin:8px 16px">See all</button>');
        more.onclick = () => { list.replaceWith(R.trackList(a.localTracks, { header: false, context: ctx })); more.remove(); R.player.markPlaying(); };
        v.appendChild(more);
      }
    }
    a.shelves.forEach((s) => v.appendChild(R.shelfEl(s)));
    if (a.description) v.appendChild(h(`<section><h2 class="section">About</h2><div class="box muted" style="max-width:800px;line-height:1.6;white-space:pre-line">${esc(a.description)}</div></section>`));
  });

  // ------------------------------------------------------------------ remote playlists & mixes
  const remoteActions = (pl, ctx, saveBody, radioSeed) => [
    { big: true, icon: 'play', title: 'Play', action: () => playAll(pl.tracks, ctx) },
    { icon: 'shuffle', title: 'Shuffle', action: () => playAll(pl.tracks, ctx, true) },
    { text: 'Save as playlist', icon: 'playlistAdd', cls: 'small', action: async () => {
      const created = await api('Playlists', { body: saveBody });
      R.toast('Created ' + created.title, 'ok');
      await R.refreshPlaylists();
      R.go('#/playlist/' + created.id);
    } },
    radioSeed ? { icon: 'radio', title: 'Start radio', action: () => R.startRadio(radioSeed) } : null,
    R.state.me?.canDownload ? { icon: 'download', title: 'Download all', action: () => R.download(pl.tracks) } : null,
    { icon: 'more', title: 'More', action: (e) => R.menu(e.currentTarget, [
      { label: 'Add to queue', icon: 'queue', action: () => { R.player.addToQueue(pl.tracks); R.toast('Added to queue'); } },
      { label: 'Add all to playlist', icon: 'playlistAdd', keepOpen: true, action: (ev) => R.addToPlaylist(ev, pl.tracks) },
      { label: 'Save songs to library', icon: 'save', action: async () => { await api('Library/Tracks', { body: { tracks: pl.tracks.filter((t) => t.source !== 'local') } }); R.toast('Saved to your library', 'ok'); } },
    ]) },
  ];

  R.route('/remote/:id', async (v, p) => {
    const pl = await api('Remote/Playlist/' + encodeURIComponent(p.id));
    v.innerHTML = '';
    const ctx = { type: 'playlist', id: p.id, title: pl.title };
    v.appendChild(header({ kind: 'Playlist', title: pl.title, cover: pl.thumbnail, desc: pl.description, sub: `${pl.author ? '<b>' + esc(pl.author) + '</b> • ' : ''}${trackSummary(pl.tracks)}` }));
    v.appendChild(actionBar(remoteActions(pl, ctx, { name: pl.title, fromRemote: p.id, description: pl.description }, { type: 'playlist', id: p.id, name: pl.title })));
    v.appendChild(R.trackList(pl.tracks, { context: ctx }));
  });

  R.route('/mix/:id', async (v, p) => {
    const pl = await api('Mix/' + encodeURIComponent(p.id));
    v.innerHTML = '';
    const ctx = { type: 'mix', id: p.id, title: pl.title };
    const card = { id: p.id, title: pl.title };
    v.appendChild(header({ kind: 'Made for you', title: pl.title, cover: pl.thumbnail, desc: pl.description, sub: trackSummary(pl.tracks), placeholder: 'mix', color: pl.thumbnail ? null : R.hashColor(card.id) }));
    const acts = remoteActions(pl, ctx, { name: pl.title, fromMix: p.id, description: pl.description }, null);
    acts.splice(3, 0, { icon: 'refresh', title: 'Refresh mix', action: () => R.render() });
    v.appendChild(actionBar(acts));
    v.appendChild(R.trackList(pl.tracks, { context: ctx, empty: 'Listen to more music to unlock this mix.' }));
  });

  // ------------------------------------------------------------------ liked & saved
  R.route('/liked', async (v) => {
    const tracks = await api('Library/Liked');
    v.innerHTML = '';
    const ctx = { type: 'liked', id: 'liked', title: 'Liked Songs' };
    v.appendChild(header({ kind: 'Playlist', title: 'Liked Songs', sub: `<b>${esc(R.state.me.name)}</b> • ${R.plural(tracks.length, 'song')}`, placeholder: 'heartFill', color: '#5038a0' }));
    v.appendChild(actionBar([
      { big: true, icon: 'play', title: 'Play', action: () => playAll(tracks, ctx) },
      { icon: 'shuffle', title: 'Shuffle', action: () => playAll(tracks, ctx, true) },
      { icon: 'radio', title: 'Radio from your likes', action: () => R.startRadio({ type: 'liked', name: 'Liked Songs' }) },
      { text: 'Save as playlist', icon: 'playlistAdd', cls: 'small', action: async () => { const pl = await api('Playlists', { body: { name: 'Liked Songs', tracks } }); R.toast('Created ' + pl.title, 'ok'); R.refreshPlaylists(); } },
      R.state.me?.canDownload ? { icon: 'download', title: 'Download streaming songs', action: () => R.download(tracks) } : null,
    ]));
    v.appendChild(R.trackList(tracks, { context: ctx, empty: 'Songs you like will appear here. Save songs by tapping the heart icon.' }));
  });

  R.route('/saved', async (v) => {
    const tracks = await api('Library/Tracks');
    v.innerHTML = '';
    const ctx = { type: 'saved', id: 'saved', title: 'Saved songs' };
    v.appendChild(header({ kind: 'Your library', title: 'Saved songs', sub: `Streaming songs saved to your library • ${R.plural(tracks.length, 'song')}`, placeholder: 'saved', color: '#1e3264' }));
    v.appendChild(actionBar([
      { big: true, icon: 'play', title: 'Play', action: () => playAll(tracks, ctx) },
      { icon: 'shuffle', title: 'Shuffle', action: () => playAll(tracks, ctx, true) },
      R.state.me?.canDownload ? { text: 'Download all', icon: 'download', cls: 'small', action: () => R.download(tracks) } : null,
    ]));
    v.appendChild(R.trackList(tracks, { context: ctx, empty: 'Use "Save to library" on any streaming song to keep it here — no download needed.' }));
  });

  // ------------------------------------------------------------------ local playlists
  async function shareModal(pl) {
    const users = await R.getUsers();
    const shares = new Map((pl.shares || []).map((s) => [R.normId(s.userId), s.canEdit]));
    const m = R.modal(`<h2>Share "${esc(pl.title)}"</h2>
      <label class="check"><input type="checkbox" id="sh-public" ${pl.isPublic ? 'checked' : ''}><span><b>Visible to everyone on this server</b><br><span class="muted" style="font-size:13px">Anyone with an account here can find and play it.</span></span></label>
      <div class="label" style="margin:18px 0 6px">Share with people</div>
      <div id="sh-users">${users.length ? users.map((u) => `<div class="user-pick">${R.avatar(u)}<div class="grow">${esc(u.name)}</div>
        <select class="input" style="width:auto" data-u="${R.normId(u.id)}"><option value="">No access</option><option value="view" ${shares.has(R.normId(u.id)) && !shares.get(R.normId(u.id)) ? 'selected' : ''}>Can listen</option><option value="edit" ${shares.get(R.normId(u.id)) ? 'selected' : ''}>Can edit (collaborative)</option></select></div>`).join('') : '<div class="muted">There are no other users on this server.</div>'}</div>
      <div class="actions"><button class="btn" data-x>Cancel</button><button class="btn white" data-ok>Save</button></div>`);
    m.querySelector('[data-x]').onclick = () => R.closeModal();
    m.querySelector('[data-ok]').onclick = async () => {
      const list = $$('select[data-u]', m).filter((s) => s.value).map((s) => ({ userId: s.dataset.u, canEdit: s.value === 'edit' }));
      try {
        await api(`Playlists/${pl.id}/Share`, { body: { public: m.querySelector('#sh-public').checked, shares: list } });
        R.closeModal();
        R.toast('Sharing updated', 'ok');
        R.refreshPlaylists();
        R.render();
      } catch (e) { R.fail(e); }
    };
  }

  /** Crops a picture to a centred square and scales it to at most 1000px, as a JPEG. */
  function squareJpeg(file) {
    return new Promise((resolve, reject) => {
      const url = URL.createObjectURL(file);
      const img = new Image();
      img.onload = () => {
        const side = Math.min(img.naturalWidth, img.naturalHeight);
        const out = Math.min(1000, side);
        const c = document.createElement('canvas');
        c.width = c.height = out;
        c.getContext('2d').drawImage(img, (img.naturalWidth - side) / 2, (img.naturalHeight - side) / 2, side, side, 0, 0, out, out);
        URL.revokeObjectURL(url);
        c.toBlob((b) => (b ? resolve(b) : reject(new Error('Could not read that picture'))), 'image/jpeg', 0.9);
      };
      img.onerror = () => { URL.revokeObjectURL(url); reject(new Error("That file isn't a picture this browser can read")); };
      img.src = url;
    });
  }

  async function editModal(pl, { pickNow = false } = {}) {
    const fallback = pl.tracks?.find((t) => t.thumbnail)?.thumbnail;
    // distinct song artwork, one per album
    const arts = [];
    for (const t of pl.tracks || []) {
      if (t.thumbnail && !arts.some((a) => a.url === t.thumbnail) && arts.length < 24) arts.push({ url: t.thumbnail, title: t.album?.name || t.title });
    }
    const current = pl.thumbnail || fallback;
    const m = R.modal(`<h2>Edit details</h2><form class="edit-pl">
      <div class="edit-cover">
        <button type="button" class="cover-pick" title="Choose photo">
          ${current ? `<img src="${esc(R.img(current))}" alt="">` : `<div class="ph">${icon('music')}</div>`}
          <span class="cover-hover">${icon('edit')}<span>Choose photo</span></span>
        </button>
        <input type="file" accept="image/jpeg,image/png,image/webp,image/*" hidden>
        <button type="button" class="btn small cover-remove ${pl.customImage ? '' : 'hidden'}">Remove photo</button>
      </div>
      ${arts.length ? `<div class="cover-songs"><div class="label">Or use a song's artwork</div><div class="cover-strip">${arts.map((a, i) => `<button type="button" data-i="${i}" title="${esc(a.title)}"><img loading="lazy" src="${esc(R.img(a.url))}" alt=""></button>`).join('')}</div></div>` : ''}
      <div class="edit-fields">
        <div class="field"><label>Name</label><input name="n" value="${esc(pl.title)}" required></div>
        <div class="field"><label>Description</label><textarea name="d" style="font-family:inherit;min-height:90px" placeholder="Add an optional description">${esc(pl.description || '')}</textarea></div>
      </div>
      <div class="actions"><button type="button" class="btn" data-x>Cancel</button><button class="btn white">Save</button></div></form>`);
    const file = m.querySelector('input[type=file]');
    const pick = m.querySelector('.cover-pick');
    const removeBtn = m.querySelector('.cover-remove');
    let cover = null; // a new picture (Blob), { url } of a song's artwork, or 'remove'
    const preview = (src) => { pick.querySelector('img, .ph').outerHTML = `<img src="${esc(src)}" alt="">`; removeBtn.classList.remove('hidden'); };
    const strip = m.querySelector('.cover-strip');
    if (strip) {
      strip.onclick = (e) => {
        const b = e.target.closest('button');
        if (!b) return;
        $$('button', strip).forEach((x) => x.classList.toggle('on', x === b));
        cover = { url: arts[+b.dataset.i].url };
        preview(R.img(cover.url));
      };
    }
    pick.onclick = () => file.click();
    file.onchange = async () => {
      const f = file.files[0];
      if (!f) return;
      try {
        cover = await squareJpeg(f);
        strip && $$('button', strip).forEach((x) => x.classList.remove('on'));
        preview(URL.createObjectURL(cover));
      } catch (err) { R.fail(err); }
    };
    removeBtn.onclick = () => {
      cover = 'remove';
      strip && $$('button', strip).forEach((x) => x.classList.remove('on'));
      pick.querySelector('img, .ph').outerHTML = fallback && !pl.customImage ? `<img src="${esc(R.img(fallback))}" alt="">` : `<div class="ph">${icon('music')}</div>`;
      removeBtn.classList.add('hidden');
    };
    m.querySelector('[data-x]').onclick = () => R.closeModal();
    m.querySelector('form').onsubmit = async (e) => {
      e.preventDefault();
      const btn = e.target.querySelector('.btn.white');
      btn.disabled = true;
      try {
        if (e.target.n.value !== pl.title || e.target.d.value !== (pl.description || '')) {
          await api('Playlists/' + pl.id, { body: { name: e.target.n.value, description: e.target.d.value } });
        }
        if (cover === 'remove') await api(`Playlists/${pl.id}/Image`, { method: 'DELETE' });
        else if (cover?.url) await api(`Playlists/${pl.id}/Image/FromArtwork`, { body: { url: cover.url } });
        else if (cover) {
          const res = await fetch(R.url(`Resonance/Playlists/${pl.id}/Image`), { method: 'POST', headers: { Authorization: R.authHeader(), 'Content-Type': 'image/jpeg' }, body: cover });
          if (!res.ok) { let msg = 'Could not save the cover'; try { msg = (await res.json()).error || msg; } catch { /* ignore */ } throw new Error(msg); }
        }
        R.closeModal();
        R.refreshPlaylists();
        R.render();
      } catch (err) { btn.disabled = false; R.fail(err); }
    };
    if (pickNow) file.click();
  }

  R.route('/playlist/:id', async (v, p) => {
    const pl = await api('Playlists/' + p.id);
    v.innerHTML = '';
    const ctx = { type: 'playlist', id: pl.id, title: pl.title };
    const isOwner = pl.ownerId && R.normId(pl.ownerId) === R.normId(R.auth.userId);
    const sharedWith = (pl.shares || []).length;
    const sub = `<b>${esc(pl.author || '')}</b>${pl.isPublic ? ` • ${icon('globe', 'small')} Public` : ''}${sharedWith ? ` • Shared with ${R.plural(sharedWith, 'person').replace('persons', 'people')}` : ''} • ${trackSummary(pl.tracks)}`;
    const hdr = header({ kind: pl.canEdit && !isOwner ? 'Collaborative playlist' : 'Playlist', title: pl.title, cover: pl.thumbnail || pl.tracks.find((t) => t.thumbnail)?.thumbnail, desc: pl.description, sub });
    if (pl.canEdit) {
      hdr.querySelector('h1').style.cursor = 'pointer';
      hdr.querySelector('h1').onclick = () => editModal(pl);
      const cv = hdr.querySelector('.cover');
      cv.classList.add('editable');
      cv.title = 'Change cover';
      cv.onclick = () => editModal(pl);
    }
    v.appendChild(hdr);
    const streaming = pl.tracks.filter((t) => t.source !== 'local' && !t.downloaded).length;
    v.appendChild(actionBar([
      { big: true, icon: 'play', title: 'Play', action: () => playAll(pl.tracks, ctx) },
      { icon: 'shuffle', title: 'Shuffle', action: () => playAll(pl.tracks, ctx, true) },
      isOwner ? { icon: 'share', title: 'Share', action: () => shareModal(pl) } : null,
      { icon: 'radio', title: 'Playlist radio', action: () => R.startRadio({ type: 'playlist', id: pl.id, name: pl.title }) },
      streaming && R.state.me?.canDownload ? { icon: 'download', title: `Download ${streaming} streaming songs to the library`, action: async () => { const r = await api('Downloads/Playlist/' + pl.id, { method: 'POST' }); R.toast(`Queued ${R.plural(r.length, 'download')}`, 'ok'); } } : null,
      { icon: 'more', title: 'More', action: (e) => R.menu(e.currentTarget, [
        pl.canEdit ? { label: 'Edit details', icon: 'edit', action: () => editModal(pl) } : null,
        pl.canEdit ? { label: 'Change cover', icon: 'upload', action: () => editModal(pl, { pickNow: true }) } : null,
        isOwner ? { label: 'Share', icon: 'share', action: () => shareModal(pl) } : null,
        { label: 'Add to queue', icon: 'queue', action: () => { R.player.addToQueue(pl.tracks); R.toast('Added to queue'); } },
        { label: 'Duplicate', icon: 'copy', action: async () => { const r = await api(`Playlists/${pl.id}/Duplicate`, { body: {} }); await R.refreshPlaylists(); R.go('#/playlist/' + r.id); } },
        { label: 'Mix with other playlists…', icon: 'mix', action: () => R.go('#/studio?with=' + pl.id) },
        '-',
        { label: 'Export as M3U', icon: 'export', action: () => exportPl(pl, 'm3u') },
        { label: 'Export as CSV', icon: 'export', action: () => exportPl(pl, 'csv') },
        { label: 'Export as text', icon: 'export', action: () => exportPl(pl, 'txt') },
        { label: 'Export as JSON', icon: 'export', action: () => exportPl(pl, 'json') },
        isOwner ? '-' : null,
        isOwner ? { label: 'Delete', icon: 'trash', action: async () => {
          if (!(await R.confirm('Delete from Your Library?', `This will delete "${pl.title}".`))) return;
          await api('Playlists/' + pl.id, { method: 'DELETE' });
          await R.refreshPlaylists();
          R.go('#/library');
        } } : null,
      ]) },
    ]));
    v.appendChild(R.trackList(pl.tracks, { context: ctx, playlist: pl, empty: "Let's find something for your playlist." }));

    if (pl.canEdit) {
      // finder + recommendations
      const finder = h(`<section><h2 class="section" style="margin-top:40px">Let's find something for your playlist</h2><div class="search-box" style="max-width:420px;margin-bottom:16px">${icon('search')}<input placeholder="Search for songs"></div><div class="found"></div><div class="recs"></div></section>`);
      const found = finder.querySelector('.found');
      const addBtn = (t) => async () => {
        await api(`Playlists/${pl.id}/Tracks`, { body: { tracks: [t] } });
        R.toast('Added to ' + pl.title, 'ok');
        R.refreshPlaylists();
        R.render();
      };
      const listWithAdd = (tracks) => {
        const list = R.trackList(tracks, { header: false, album: true, context: ctx });
        $$('.tr', list).forEach((row) => {
          const b = h('<button class="btn small" style="margin-left:8px">Add</button>');
          b.onclick = (e) => { e.stopPropagation(); addBtn(row._track)().catch(R.fail); };
          row.querySelector('.end').prepend(b);
        });
        return list;
      };
      finder.querySelector('input').addEventListener('input', R.debounce(async (e) => {
        const q = e.target.value.trim();
        if (!q) { found.innerHTML = ''; return; }
        try {
          const res = await api('Search?q=' + encodeURIComponent(q));
          found.replaceChildren(listWithAdd([...res.localTracks.slice(0, 4), ...res.songs.slice(0, 8)]));
        } catch (err) { R.fail(err); }
      }, 400));
      v.appendChild(finder);
      if (pl.tracks.length) {
        api('Radio', { body: { type: 'playlist', id: pl.id, name: pl.title } }).then((st) => {
          const have = new Set(pl.tracks.map((t) => t.key));
          const recs = st.tracks.filter((t) => !have.has(t.key)).slice(0, 10);
          if (!recs.length || !finder.isConnected) return;
          const box = finder.querySelector('.recs');
          box.appendChild(h('<h2 class="section">Recommended <span class="muted" style="font-size:14px;font-weight:500">Based on what\'s in this playlist</span></h2>'));
          box.appendChild(listWithAdd(recs));
        }).catch(() => {});
      }
    }
  });

  async function exportPl(pl, format) {
    const res = await api(`Playlists/${pl.id}/Export?format=${format}`, { raw: true });
    const blob = await res.blob();
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = `${pl.title.replace(/[\\/:*?"<>|]/g, '_')}.${format}`;
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 5000);
  }

  // ------------------------------------------------------------------ library
  R.route('/library', async (v, p, q) => {
    const tab = q.get('tab') || 'playlists';
    v.innerHTML = '';
    v.appendChild(h('<h1 style="font-size:32px;margin:16px 0 0">Your Library</h1>'));
    const tabs = h('<div class="tabs"></div>');
    [['playlists', 'Playlists'], ['albums', 'Albums'], ['artists', 'Artists'], ['local-albums', 'Local albums'], ['local-artists', 'Local artists']].forEach(([k, label]) => {
      tabs.appendChild(h(`<a class="pill ${k === tab ? 'active' : ''}" href="#/library?tab=${k}">${label}</a>`));
    });
    v.appendChild(tabs);
    const body = h('<div><div class="loading"><div class="spinner"></div></div></div>');
    v.appendChild(body);
    const grid = (cards) => {
      const g = h('<div class="grid"></div>');
      cards.forEach((c) => g.appendChild(R.cardEl(c)));
      return g;
    };
    if (tab === 'playlists') {
      const ov = await api('Library');
      body.innerHTML = '';
      const g = h('<div class="grid"></div>');
      const liked = h(`<div class="card" style="grid-column:span 2;background:linear-gradient(135deg,#450af5,#8e8ee5);display:flex;flex-direction:column;justify-content:flex-end;min-height:220px"><div style="font-size:32px;font-weight:900">Liked Songs</div><div>${R.plural(ov.likedCount, 'liked song')}</div><button class="fab">${icon('play')}</button></div>`);
      liked.onclick = (e) => e.target.closest('.fab') ? R.playCard({ type: 'mix', id: 'liked', title: 'Liked Songs' }) : R.go('#/liked');
      g.appendChild(liked);
      const saved = R.cardEl({ type: 'mix', source: 'generated', id: 'saved', title: 'Saved songs', subtitle: R.plural(ov.savedCount, 'song'), color: '#1e3264' });
      saved.onclick = () => R.go('#/saved');
      saved.querySelector('.fab').onclick = async (e) => { e.stopPropagation(); playAll(await api('Library/Tracks'), { type: 'saved', title: 'Saved songs' }); };
      g.appendChild(saved);
      ov.playlists.forEach((pl) => {
        const c = R.cardEl({ type: 'playlist', source: 'local', id: pl.id, title: pl.title, subtitle: `${pl.author ? 'By ' + pl.author + ' • ' : ''}${R.plural(pl.trackCount || 0, 'song')}`, thumbnail: pl.thumbnail });
        c.oncontextmenu = (e) => { e.preventDefault(); R.playlistMenu(e, pl); };
        g.appendChild(c);
      });
      const add = h(`<div class="card"><div class="art" style="display:flex;align-items:center;justify-content:center">${icon('plus')}</div><div class="t">New playlist</div><div class="s">Create, mix, blend or import</div></div>`);
      add.onclick = (e) => R.menu(e, [
        { label: 'Create playlist', icon: 'plus', action: () => $('#new-playlist').click() },
        { label: 'Mix playlists', icon: 'mix', action: () => R.go('#/studio') },
        { label: 'Create a Blend', icon: 'blend', action: () => R.go('#/blend') },
        { label: 'Import from Spotify, Apple Music or a file', icon: 'import', action: () => R.go('#/import') },
      ]);
      g.appendChild(add);
      body.appendChild(g);
    } else if (tab === 'albums') {
      const ov = await api('Library');
      body.replaceChildren(ov.albums.length ? grid(ov.albums) : empty('No saved albums', 'Save albums from YouTube Music to see them here. Albums in your Jellyfin library are under "Local albums".'));
    } else if (tab === 'artists') {
      const ov = await api('Library');
      body.replaceChildren(ov.artists.length ? grid(ov.artists) : empty('Follow your first artist', 'Follow artists you like to get them in Release Radar and your mixes.'));
    } else if (tab === 'local-albums') {
      const sort = q.get('sort') || 'added';
      const albums = await api('Library/LocalAlbums?sort=' + sort);
      body.innerHTML = '';
      const sorter = h(`<div class="chips">${[['added', 'Recently added'], ['name', 'Name'], ['artist', 'Artist'], ['year', 'Year']].map(([k, l]) => `<a class="pill ${k === sort ? 'active' : ''}" href="#/library?tab=local-albums&sort=${k}">${l}</a>`).join('')}</div>`);
      body.appendChild(sorter);
      body.appendChild(albums.length ? grid(albums) : empty('No albums', 'Your Jellyfin music libraries are empty.'));
    } else if (tab === 'local-artists') {
      const artists = await api('Library/LocalArtists');
      body.replaceChildren(artists.length ? grid(artists) : empty('No artists', 'Your Jellyfin music libraries are empty.'));
    }
  });

  // ------------------------------------------------------------------ mix studio
  R.route('/studio', async (v, p, q) => {
    await R.refreshPlaylists();
    const pre = new Set((q.get('with') || '').split(',').filter(Boolean));
    v.innerHTML = '';
    v.appendChild(header({ kind: 'Mix studio', title: 'Mix playlists', sub: 'Combine playlists into something new — interleave them, smart-shuffle them, and sprinkle in new discoveries.', placeholder: 'mix', color: '#7d4b32' }));
    const form = h(`<div style="margin-top:24px;max-width:900px">
      <div class="box"><div class="label" style="margin-bottom:10px">1. Pick playlists</div>
        <label class="check"><input type="checkbox" data-liked> Liked Songs</label>
        <div id="mx-pls">${R.state.playlists.map((pl) => `<label class="check"><input type="checkbox" value="${pl.id}" ${pre.has(pl.id) ? 'checked' : ''}> ${esc(pl.title)} <span class="dim">${R.plural(pl.trackCount || 0, 'song')}</span></label>`).join('')}</div>
        <div class="field" style="margin-top:12px"><label>Extra YouTube Music playlists or albums (links or ids, one per line)</label><textarea id="mx-remote" style="min-height:60px" placeholder="https://music.youtube.com/playlist?list=…"></textarea></div>
      </div>
      <div class="box"><div class="label" style="margin-bottom:10px">2. How should they blend?</div>
        <div class="row">
          <div class="field grow"><label>Mode</label><select id="mx-mode"><option value="smart">Smart shuffle (spread artists out)</option><option value="interleave">Interleave (take turns)</option><option value="shuffle">Random shuffle</option><option value="append">One after another</option></select></div>
          <div class="field" style="width:160px"><label>Max songs</label><input id="mx-max" type="number" min="0" placeholder="All"></div>
        </div>
        <div class="field"><label>Discovery: <span id="mx-disc-v">0</span>% new recommendations</label><input id="mx-disc" type="range" min="0" max="50" step="5" value="0"></div>
        <label class="check"><input type="checkbox" id="mx-dedupe" checked> Remove duplicates</label>
      </div>
      <div class="box"><div class="label" style="margin-bottom:10px">3. Save</div>
        <div class="row"><div class="field grow"><label>Name</label><input id="mx-name" value="My Mix"></div></div>
        <label class="check"><input type="checkbox" id="mx-public"> Visible to everyone on this server</label>
      </div>
      <div class="row"><button class="btn" id="mx-preview">Preview</button><button class="btn primary" id="mx-save">Create playlist</button></div>
      <div id="mx-out" style="margin-top:24px"></div>
    </div>`);
    v.appendChild(form);
    const disc = form.querySelector('#mx-disc');
    disc.style.setProperty('--p', '0%');
    disc.oninput = () => { form.querySelector('#mx-disc-v').textContent = disc.value; disc.style.setProperty('--p', (disc.value * 2) + '%'); };
    const remoteIds = () => form.querySelector('#mx-remote').value.split(/\s+/).map((s) => s.trim()).filter(Boolean).map((s) => {
      try { const u = new URL(s); return u.searchParams.get('list') || u.pathname.split('/').pop(); } catch { return s; }
    });
    const req = (preview) => ({
      name: form.querySelector('#mx-name').value || 'My Mix',
      playlistIds: $$('#mx-pls input:checked', form).map((i) => i.value),
      remotePlaylistIds: remoteIds(),
      includeLiked: form.querySelector('[data-liked]').checked,
      mode: form.querySelector('#mx-mode').value,
      maxTracks: +form.querySelector('#mx-max').value || 0,
      discoveryPercent: +disc.value,
      dedupe: form.querySelector('#mx-dedupe').checked,
      public: form.querySelector('#mx-public').checked,
      previewOnly: preview,
    });
    const run = async (preview, btn) => {
      const r = req(preview);
      if (!r.playlistIds.length && !r.remotePlaylistIds.length && !r.includeLiked) return R.toast('Pick at least one playlist', 'err');
      btn.disabled = true;
      const out = form.querySelector('#mx-out');
      out.innerHTML = '<div class="loading"><div class="spinner"></div></div>';
      try {
        const res = await api('Playlists/Mix', { body: r });
        if (res.playlistId) {
          R.toast('Mix created', 'ok');
          await R.refreshPlaylists();
          R.go('#/playlist/' + res.playlistId);
          return;
        }
        out.innerHTML = `<h2 class="section">Preview <span class="muted" style="font-size:14px;font-weight:500">${trackSummary(res.tracks)}</span></h2>`;
        out.appendChild(R.trackList(res.tracks, { context: { type: 'mix', title: r.name } }));
      } catch (e) { out.innerHTML = ''; R.fail(e); } finally { btn.disabled = false; }
    };
    form.querySelector('#mx-preview').onclick = (e) => run(true, e.currentTarget);
    form.querySelector('#mx-save').onclick = (e) => run(false, e.currentTarget);
  });

  // ------------------------------------------------------------------ blend
  R.route('/blend', async (v) => {
    const users = await R.getUsers();
    v.innerHTML = '';
    v.appendChild(header({ kind: 'Blend', title: 'Create a Blend', sub: 'A shared playlist mixing the tastes of people on this server. Everyone in the Blend can see and edit it.', placeholder: 'blend', color: '#0d73ec' }));
    if (!users.length) { v.appendChild(empty('No one to blend with', 'Blends need at least one other user on this Jellyfin server.')); return; }
    const form = h(`<div style="margin-top:24px;max-width:640px"><div class="box"><div class="label" style="margin-bottom:10px">Who's in?</div>${users.map((u) => `<label class="user-pick check"><input type="checkbox" value="${R.normId(u.id)}">${R.avatar(u)}${esc(u.name)}</label>`).join('')}</div>
      <div class="box"><div class="row"><div class="field grow"><label>Name (optional)</label><input id="bl-name" placeholder="e.g. Road trip"></div><div class="field" style="width:140px"><label>Songs</label><input id="bl-size" type="number" min="10" max="200" value="50"></div></div></div>
      <button class="btn primary" id="bl-go">Create Blend</button></div>`);
    v.appendChild(form);
    form.querySelector('#bl-go').onclick = async (e) => {
      const ids = $$('input[type=checkbox]:checked', form).map((i) => i.value);
      if (!ids.length) return R.toast('Pick at least one person', 'err');
      e.currentTarget.disabled = true;
      e.currentTarget.innerHTML = '<span class="spinner small"></span> Blending…';
      try {
        const r = await api('Playlists/Blend', { body: { userIds: ids, name: form.querySelector('#bl-name').value || null, size: +form.querySelector('#bl-size').value || 50 } });
        await R.refreshPlaylists();
        R.go('#/playlist/' + r.playlistId);
      } catch (err) { R.fail(err); e.target.disabled = false; e.target.textContent = 'Create Blend'; }
    };
  });

  // ------------------------------------------------------------------ history
  R.route('/history', async (v) => {
    const events = await api('History?limit=500');
    v.innerHTML = '';
    const head = h('<div class="row" style="margin-top:16px"><h1 class="grow" style="font-size:32px;margin:0">Recently played</h1><button class="btn small">Clear history</button></div>');
    head.querySelector('button').onclick = async () => {
      if (!(await R.confirm('Clear listening history?', 'This resets the history used for your mixes and recommendations.', 'Clear'))) return;
      await api('History', { method: 'DELETE' });
      R.render();
    };
    v.appendChild(head);
    if (!events.length) { v.appendChild(empty('Nothing yet', 'Songs you play will show up here.')); return; }
    const groups = new Map();
    for (const e of events) {
      const d = new Date(e.playedAt);
      const key = d.toDateString() === new Date().toDateString() ? 'Today' : d.toDateString() === new Date(Date.now() - 864e5).toDateString() ? 'Yesterday' : d.toLocaleDateString(undefined, { weekday: 'long', month: 'short', day: 'numeric' });
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push({
        source: e.videoId && !e.itemId ? 'youtube' : e.itemId && !e.videoId ? 'local' : e.key?.startsWith('jf:') ? 'local' : 'youtube',
        key: e.key, videoId: e.videoId, itemId: e.itemId, title: e.title, artists: e.artists, album: e.album ? { name: e.album } : null, thumbnail: e.thumbnail,
      });
    }
    for (const [k, tracks] of groups) {
      v.appendChild(h(`<h2 class="section">${esc(k)}</h2>`));
      v.appendChild(R.trackList(tracks, { header: false, numbers: false, context: { type: 'history', title: 'Recently played' } }));
    }
  });

  // ------------------------------------------------------------------ downloads
  let dlTimer = null;
  R.route('/downloads', async (v) => {
    clearInterval(dlTimer);
    v.innerHTML = '';
    const head = h(`<div class="row" style="margin-top:16px"><h1 class="grow" style="font-size:32px;margin:0">Downloads</h1><button class="btn small">Clear finished</button></div>`);
    head.querySelector('button').onclick = async () => { await api('Downloads', { method: 'DELETE' }); draw(); };
    v.appendChild(head);
    v.appendChild(h('<p class="muted">Songs are downloaded into the server\'s music library and replace their streaming versions in your playlists automatically.</p>'));
    const list = h('<div></div>');
    v.appendChild(list);
    async function draw() {
      if (!list.isConnected) { clearInterval(dlTimer); return; }
      let items;
      try { items = await api('Downloads'); } catch (e) { list.replaceChildren(empty('Downloads unavailable', e.message)); clearInterval(dlTimer); return; }
      if (!items.length) { list.replaceChildren(empty('No downloads', 'Use "Download" on songs, albums or playlists to add them to your music library.')); return; }
      list.innerHTML = '';
      items.sort((a, b) => new Date(b.createdAt) - new Date(a.createdAt));
      for (const d of items) {
        const t = d.track;
        const active = ['queued', 'downloading', 'processing', 'scanning'].includes(d.status);
        const row = h(`<div class="dl-row"><img src="${esc(R.img(t.thumbnail))}" alt=""><div style="min-width:0"><div style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(t.title)}</div><div class="muted" style="font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(R.artistNames(t))}${d.error ? ' • <span class="error">' + esc(d.error) + '</span>' : ''}${d.path ? ' • <span class="dim">' + esc(d.path) + '</span>' : ''}</div></div>
          <div>${active ? `<div class="bar"><div style="width:${Math.round(d.progress || 0)}%"></div></div>` : ''}</div>
          <div class="row" style="justify-content:flex-end"><span class="status ${esc(d.status)}">${esc(d.status)}</span>${active ? `<button class="icon-btn" data-c title="Cancel">${icon('close', 'small')}</button>` : ''}${d.status === 'failed' || d.status === 'cancelled' ? `<button class="icon-btn" data-r title="Retry">${icon('refresh', 'small')}</button>` : ''}</div></div>`);
        row.querySelector('[data-c]')?.addEventListener('click', async () => { await api('Downloads/' + d.id, { method: 'DELETE' }); draw(); });
        row.querySelector('[data-r]')?.addEventListener('click', async () => { await api(`Downloads/${d.id}/Retry`, { method: 'POST' }); draw(); });
        list.appendChild(row);
      }
    }
    await draw();
    dlTimer = setInterval(draw, 2000);
  });

  // ------------------------------------------------------------------ import
  R.route('/import', async (v) => {
    v.innerHTML = '';
    v.appendChild(header({ kind: 'Import', title: 'Bring your music', sub: 'Move playlists from Spotify, Apple Music, YouTube Music, iTunes or plain text files into playable Jellyfin playlists. Songs in your library are used first; everything else streams.', placeholder: 'import', color: '#27856a' }));
    const box = h(`<div style="margin-top:24px;max-width:900px">
      <div class="tabs"><button class="pill active" data-m="url">${icon('link', 'small')} Link</button><button class="pill" data-m="file">${icon('upload', 'small')} File</button><button class="pill" data-m="text">${icon('edit', 'small')} Paste text</button></div>
      <div class="box">
        <div data-p="url"><div class="field"><label>Playlist or album link</label><input id="im-url" placeholder="https://open.spotify.com/playlist/… • https://music.apple.com/… • https://music.youtube.com/playlist?list=…"></div>
          <p class="muted" style="font-size:13px;margin:0">Spotify: public playlists, albums and Liked Songs exports. Without Spotify API credentials (set by your admin) only the first 100 songs of a playlist can be read — use a file export (e.g. Exportify CSV) for bigger playlists.</p></div>
        <div data-p="file" class="hidden"><div class="field"><label>File</label><input id="im-file" type="file" accept=".txt,.csv,.tsv,.m3u,.m3u8,.json,.xml,.pls"></div>
          <p class="muted" style="font-size:13px;margin:0">Supported: Spotify account data (Playlist1.json, YourLibrary.json), Exportify/TuneMyMusic/Soundiiz CSV, Apple Music / iTunes Library.xml (choose which playlists to import), M3U/M3U8, and text files.</p></div>
        <div data-p="text" class="hidden"><div class="field"><label>One song per line</label><textarea id="im-text" placeholder="Daft Punk - Get Lucky&#10;Radiohead – Weird Fishes/Arpeggi&#10;Bohemian Rhapsody by Queen&#10;https://music.youtube.com/watch?v=…"></textarea></div>
          <div class="field" style="max-width:280px"><label>Line format</label><select id="im-format"><option value="">Detect automatically</option><option value="artist-title">Artist - Title</option><option value="title-artist">Title - Artist</option><option value="title">Title only</option></select></div></div>
      </div>
      <div class="box"><div class="label" style="margin-bottom:10px">Options</div>
        <div class="row"><div class="field grow"><label>Playlist name (optional)</label><input id="im-name" placeholder="Use the original name"></div>
          <div class="field grow"><label>Songs not in your library</label><select id="im-missing"><option value="stream">Stream them from YouTube Music</option>${R.state.me?.canDownload ? '<option value="download">Stream now and download to the library</option>' : ''}<option value="skip">Leave them out</option></select></div></div>
        <label class="check"><input type="checkbox" id="im-review" checked> Let me review matches before creating the playlist</label>
        <label class="check"><input type="checkbox" id="im-save"> Also save streaming songs to my library</label>
        <label class="check"><input type="checkbox" id="im-public"> Visible to everyone on this server</label>
      </div>
      <div class="row"><button class="btn primary" id="im-go">Import</button><span id="im-status" class="muted"></span></div>
      <div id="im-select" style="margin-top:20px"></div>
      <h2 class="section">Previous imports</h2><div id="im-jobs"></div>
    </div>`);
    v.appendChild(box);
    let mode = 'url';
    $$('[data-m]', box).forEach((b) => { b.onclick = () => {
      mode = b.dataset.m;
      $$('[data-m]', box).forEach((x) => x.classList.toggle('active', x === b));
      $$('[data-p]', box).forEach((x) => x.classList.toggle('hidden', x.dataset.p !== mode));
    }; });

    const options = (select) => ({
      missing: box.querySelector('#im-missing').value,
      autoCreate: !box.querySelector('#im-review').checked,
      name: box.querySelector('#im-name').value || null,
      public: box.querySelector('#im-public').checked,
      saveToLibrary: box.querySelector('#im-save').checked,
      select,
    });
    const status = box.querySelector('#im-status');
    const input = async () => {
      if (mode === 'url') {
        const url = box.querySelector('#im-url').value.trim();
        if (!url) throw new Error('Paste a link first');
        return { url };
      }
      if (mode === 'text') {
        const content = box.querySelector('#im-text').value;
        if (!content.trim()) throw new Error('Paste some songs first');
        return { content, fileName: 'pasted.txt', lineFormat: box.querySelector('#im-format').value || null };
      }
      const f = box.querySelector('#im-file').files[0];
      if (!f) throw new Error('Choose a file first');
      return { content: await f.text(), fileName: f.name };
    };
    const startJob = async (inp, select) => {
      const job = await api('Import', { body: { input: inp, options: options(select) } });
      R.go('#/import/' + job.id);
    };
    box.querySelector('#im-go').onclick = async (e) => {
      const btn = e.currentTarget;
      try {
        btn.disabled = true;
        status.textContent = 'Reading…';
        const inp = await input();
        const isLibrary = (inp.fileName || '').toLowerCase().endsWith('.xml') || /YourLibrary|Playlist\d*\.json/i.test(inp.fileName || '');
        if (isLibrary || (inp.content && inp.content.length > 200000)) {
          const lists = await api('Import/Preview', { body: inp });
          if (lists.length > 1) {
            status.textContent = '';
            const sel = box.querySelector('#im-select');
            sel.innerHTML = `<div class="box"><div class="row"><div class="label grow">Found ${lists.length} playlists — choose what to import</div><button class="pill" data-all>Select all</button></div>${lists.map((l) => `<label class="check"><input type="checkbox" value="${l.index}" checked> ${esc(l.name)} <span class="dim">${R.plural(l.trackCount, 'song')}</span></label>`).join('')}<div class="row" style="margin-top:12px"><button class="btn primary">Import selected</button></div></div>`;
            sel.querySelector('[data-all]').onclick = () => $$('input', sel).forEach((i) => { i.checked = true; });
            sel.querySelector('.btn.primary').onclick = () => {
              const chosen = $$('input:checked', sel).map((i) => +i.value);
              if (!chosen.length) return R.toast('Select at least one playlist', 'err');
              startJob(inp, chosen).catch(R.fail);
            };
            btn.disabled = false;
            return;
          }
        }
        await startJob(inp, null);
      } catch (err) {
        status.textContent = '';
        R.fail(err);
        btn.disabled = false;
      }
    };

    const jobs = await api('Import').catch(() => []);
    const jl = box.querySelector('#im-jobs');
    if (!jobs.length) jl.innerHTML = '<div class="muted">No imports yet.</div>';
    jobs.sort((a, b) => new Date(b.createdAt) - new Date(a.createdAt)).forEach((j) => {
      const names = j.playlists.map((p) => p.name).join(', ') || j.inputSummary || 'Import';
      const total = j.playlists.reduce((a, p) => a + p.total, 0);
      const row = h(`<div class="imp-row" style="cursor:pointer"><div class="ph" style="width:44px;height:44px;border-radius:4px">${icon('import')}</div><div style="min-width:0"><div style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${esc(names)}</div><div class="muted" style="font-size:13px">${new Date(j.createdAt).toLocaleString()} • ${R.plural(total, 'song')}</div></div><span class="status ${j.status === 'done' ? 'done' : j.status === 'failed' ? 'failed' : ''}">${esc(j.status)}</span><div class="row" style="justify-content:flex-end"><button class="icon-btn" title="Delete record">${icon('trash', 'small')}</button></div></div>`);
      row.onclick = async (e) => {
        if (e.target.closest('button')) { await api('Import/' + j.id, { method: 'DELETE' }); row.remove(); return; }
        R.go('#/import/' + j.id);
      };
      jl.appendChild(row);
    });
  });

  let impTimer = null;
  R.route('/import/:id', async (v, p) => {
    clearTimeout(impTimer);
    const draw = async () => {
      if (!v.isConnected && v.dataset.drawn) return;
      const job = await api('Import/' + p.id);
      v.dataset.drawn = '1';
      v.innerHTML = '';
      const running = ['reading', 'matching', 'creating'].includes(job.status);
      v.appendChild(h(`<div class="row" style="margin-top:16px"><h1 class="grow" style="font-size:32px;margin:0">${esc(job.playlists.map((x) => x.name).join(', ') || 'Import')}</h1><a class="btn small" href="#/import">New import</a></div>`));
      if (running) {
        const label = { reading: 'Reading your playlist…', matching: 'Finding your songs…', creating: 'Creating playlists…' }[job.status];
        const box = h(`<div class="box" style="margin-top:20px"><div class="row" style="margin-bottom:10px"><span class="spinner small"></span><b>${label}</b><span class="muted grow">${Math.round(job.progress || 0)}%</span><button class="btn small">Cancel</button></div><div class="bar"><div style="width:${Math.round(job.progress || 0)}%"></div></div></div>`);
        box.querySelector('button').onclick = async () => { await api(`Import/${job.id}/Cancel`, { method: 'POST' }); draw(); };
        v.appendChild(box);
        impTimer = setTimeout(() => v.isConnected && draw().catch(R.fail), 1200);
      }
      if (job.status === 'failed' || job.status === 'cancelled') {
        v.appendChild(h(`<div class="box" style="margin-top:20px"><b class="error">${job.status === 'failed' ? 'Import failed' : 'Import cancelled'}</b><p class="muted">${esc(job.error || '')}</p></div>`));
      }
      if (job.status === 'done') {
        const done = h('<div class="box" style="margin-top:20px"><b style="color:var(--accent)">Import complete</b><div class="row" style="margin-top:12px"></div></div>');
        job.playlists.filter((x) => x.playlistId).forEach((x) => done.querySelector('.row').appendChild(h(`<a class="btn white small" href="#/playlist/${R.normId(x.playlistId)}">Open ${esc(x.name)}</a>`)));
        v.appendChild(done);
      }
      if (job.status === 'review' || job.status === 'done') {
        const fin = h(`<div class="box" style="margin-top:20px"><div class="row"><div class="grow"><b>Review matches</b><div class="muted" style="font-size:13px">Untick songs to leave them out, or click a match to pick a different version.</div></div>
          <label class="check"><input type="checkbox" id="rv-low" ${job.options.includeLowConfidence ? 'checked' : ''}> Include low-confidence matches</label>
          <button class="btn primary">${job.status === 'done' ? 'Update playlists' : 'Create playlist' + (job.playlists.length > 1 ? 's' : '')}</button></div></div>`);
        fin.querySelector('.btn.primary').onclick = async (e) => {
          e.currentTarget.disabled = true;
          try {
            await api(`Import/${job.id}/Finalize`, { body: { includeLowConfidence: fin.querySelector('#rv-low').checked } });
            await R.refreshPlaylists();
            draw();
          } catch (err) { R.fail(err); e.currentTarget.disabled = false; }
        };
        if (job.status === 'review') v.appendChild(fin);
      }
      job.playlists.forEach((pl, pi) => {
        if (!pl.entries.length) return;
        const total = pl.entries.length;
        v.appendChild(h(`<h2 class="section">${esc(pl.name)}</h2>`));
        if (pl.warnings?.length) v.appendChild(h(`<div class="box" style="border-left:3px solid #f5a623">${pl.warnings.map((w) => `<div>${esc(w)}</div>`).join('')}</div>`));
        v.appendChild(h(`<div class="stats"><div><b>${total}</b><span class="muted">songs</span></div><div><b style="color:var(--accent)">${pl.localCount}</b><span class="muted">in your library</span></div><div><b style="color:#8ab4f8">${pl.streamCount}</b><span class="muted">streaming</span></div><div><b style="color:var(--danger)">${pl.missingCount}</b><span class="muted">not found</span></div></div>`));
        const table = h('<table class="review"><thead><tr><th style="width:36px"></th><th>Original</th><th>Match</th><th style="width:110px">Status</th></tr></thead><tbody></tbody></table>');
        const tb = table.querySelector('tbody');
        pl.entries.forEach((e) => {
          const m = e.match;
          const low = m && m.status !== 'missing' && m.score < 75;
          const st = !m ? 'pending' : m.status === 'missing' ? 'missing' : low ? 'low' : m.status;
          const t = m?.track;
          const tr = h(`<tr class="${e.include ? '' : 'excluded'}"><td><input type="checkbox" ${e.include ? 'checked' : ''}></td>
            <td class="src">${esc(e.source.title)}<div class="dim" style="font-size:12px">${esc((e.source.artists || []).join(', '))}${e.source.album ? ' • ' + esc(e.source.album) : ''}</div></td>
            <td>${t ? `<div class="match-cell" style="cursor:pointer"><img src="${esc(R.img(t.thumbnail))}" alt=""><div style="min-width:0"><div>${esc(t.title)}</div><div class="dim" style="font-size:12px">${esc(R.artistNames(t))}${t.album ? ' • ' + esc(t.album.name) : ''}${t.duration ? ' • ' + R.fmt(t.duration) : ''}</div></div></div>` : '<button class="pill" style="font-size:12px">Search…</button>'}</td>
            <td><span class="status ${st}">${st === 'low' ? 'check' : st}</span>${m ? `<div class="dim" style="font-size:11px">${m.score}%</div>` : ''}</td></tr>`);
          tr.querySelector('input').onchange = async (ev) => {
            try {
              await api(`Import/${job.id}/Entries/${pi}/${e.index}`, { body: { include: ev.target.checked } });
              tr.classList.toggle('excluded', !ev.target.checked);
            } catch (err) { R.fail(err); }
          };
          const pick = tr.querySelector('.match-cell, td:nth-child(3) button');
          if (pick) pick.onclick = () => pickModal(job, pi, e, draw);
          if (t) tr.querySelector('img').onclick = (ev) => { ev.stopPropagation(); R.player.playTracks([t], 0); };
          tb.appendChild(tr);
        });
        v.appendChild(table);
      });
    };
    await draw();
  });

  function pickModal(job, pi, entry, redraw) {
    const m = entry.match || { candidates: [] };
    const q0 = `${(entry.source.artists || []).join(' ')} ${entry.source.title}`.trim();
    const md = R.modal(`<h2>Choose a match</h2><div class="muted" style="margin-bottom:12px">For: <b>${esc(entry.source.title)}</b> — ${esc((entry.source.artists || []).join(', '))}${entry.source.duration ? ' • ' + R.fmt(entry.source.duration) : ''}</div>
      <div class="search-box" style="max-width:none;margin-bottom:12px">${icon('search')}<input value="${esc(q0)}"><button class="btn small" style="margin:4px 0">Search</button></div>
      <div class="cands"></div><div class="actions"><button class="btn" data-x>Close</button></div>`, { wide: true });
    md.querySelector('[data-x]').onclick = () => R.closeModal();
    const list = md.querySelector('.cands');
    const show = (cands) => {
      list.innerHTML = cands.length ? '' : '<div class="muted">No candidates. Try another search.</div>';
      cands.forEach((t) => {
        const c = h(`<div class="cand"><img src="${esc(R.img(t.thumbnail))}" alt=""><div class="grow" style="min-width:0"><div>${esc(t.title)} ${t.source === 'local' ? '<span class="tag local">LIBRARY</span>' : ''}</div><div class="dim" style="font-size:12px">${esc(R.artistNames(t))}${t.album ? ' • ' + esc(t.album.name) : ''}${t.duration ? ' • ' + R.fmt(t.duration) : ''}</div></div><button class="icon-btn" title="Preview">${icon('play', 'small')}</button><button class="btn small">Use</button></div>`);
        c.querySelector('.icon-btn').onclick = (e) => { e.stopPropagation(); R.player.playTracks([t], 0); };
        c.querySelector('.btn').onclick = async () => {
          try {
            await api(`Import/${job.id}/Entries/${pi}/${entry.index}`, { body: { track: t, include: true } });
            R.closeModal();
            redraw();
          } catch (err) { R.fail(err); }
        };
        list.appendChild(c);
      });
    };
    show(m.candidates || []);
    const search = async () => {
      list.innerHTML = '<div class="loading"><div class="spinner"></div></div>';
      try {
        const e = await api(`Import/${job.id}/Entries/${pi}/${entry.index}/Rematch`, { body: { query: md.querySelector('input').value } });
        entry.match = e.match;
        show(e.match?.candidates || []);
      } catch (err) { list.innerHTML = ''; R.fail(err); }
    };
    md.querySelector('.search-box .btn').onclick = search;
    md.querySelector('input').onkeydown = (e) => { if (e.key === 'Enter') search(); };
  }

  R.start();
})();
