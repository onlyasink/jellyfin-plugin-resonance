/* wave.form web player (the Resonance plugin) — core: auth, API, router, UI helpers, player. Views live in views.js. */
(() => {
  'use strict';

  const R = (window.R = {});

  // ------------------------------------------------------------------ icons
  const ICONS = {
    home: 'M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z',
    search: 'M15.5 14h-.79l-.28-.27A6.47 6.47 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z',
    explore: 'M12 10.9c-.61 0-1.1.49-1.1 1.1s.49 1.1 1.1 1.1c.61 0 1.1-.49 1.1-1.1s-.49-1.1-1.1-1.1zM12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm2.19 12.19L6 18l3.81-8.19L18 6l-3.81 8.19z',
    library: 'M20 2H8c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm-2 5h-3v5.5a2.5 2.5 0 0 1-5 0 2.5 2.5 0 0 1 2.5-2.5c.57 0 1.08.19 1.5.51V5h4v2zM4 6H2v14c0 1.1.9 2 2 2h14v-2H4V6z',
    plus: 'M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z',
    mix: 'M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z',
    blend: 'M16 11c1.66 0 2.99-1.34 2.99-3S17.66 5 16 5c-1.66 0-3 1.34-3 3s1.34 3 3 3zm-8 0c1.66 0 2.99-1.34 2.99-3S9.66 5 8 5C6.34 5 5 6.34 5 8s1.34 3 3 3zm0 2c-2.33 0-7 1.17-7 3.5V19h14v-2.5c0-2.33-4.67-3.5-7-3.5zm8 0c-.29 0-.62.02-.97.05 1.16.84 1.97 1.97 1.97 3.45V19h6v-2.5c0-2.33-4.67-3.5-7-3.5z',
    import: 'M19 12v7H5v-7H3v7c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2v-7h-2zm-6 .67 2.59-2.58L17 11.5l-5 5-5-5 1.41-1.41L11 12.67V3h2z',
    download: 'M19 9h-4V3H9v6H5l7 7 7-7zM5 18v2h14v-2H5z',
    downloaded: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z',
    history: 'M13 3a9 9 0 0 0-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42A8.954 8.954 0 0 0 13 21a9 9 0 0 0 0-18zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z',
    left: 'M15.41 7.41 14 6l-6 6 6 6 1.41-1.41L10.83 12z',
    right: 'M10 6 8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6z',
    close: 'M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z',
    heart: 'M16.5 3c-1.74 0-3.41.81-4.5 2.09C10.91 3.81 9.24 3 7.5 3 4.42 3 2 5.42 2 8.5c0 3.78 3.4 6.86 8.55 11.54L12 21.35l1.45-1.32C18.6 15.36 22 12.28 22 8.5 22 5.42 19.58 3 16.5 3zm-4.4 15.55-.1.1-.1-.1C7.14 14.24 4 11.39 4 8.5 4 6.5 5.5 5 7.5 5c1.54 0 3.04.99 3.57 2.36h1.87C13.46 5.99 14.96 5 16.5 5c2 0 3.5 1.5 3.5 3.5 0 2.89-3.14 5.74-7.9 10.05z',
    heartFill: 'M12 21.35l-1.45-1.32C5.4 15.36 2 12.28 2 8.5 2 5.42 4.42 3 7.5 3c1.74 0 3.41.81 4.5 2.09C13.09 3.81 14.76 3 16.5 3 19.58 3 22 5.42 22 8.5c0 3.78-3.4 6.86-8.55 11.54L12 21.35z',
    shuffle: 'M10.59 9.17 5.41 4 4 5.41l5.17 5.17 1.42-1.41zM14.5 4l2.04 2.04L4 18.59 5.41 20 17.96 7.46 20 9.5V4h-5.5zm.33 9.41-1.41 1.41 3.13 3.13L14.5 20H20v-5.5l-2.04 2.04-3.13-3.13z',
    prev: 'M6 6h2v12H6zm3.5 6 8.5 6V6z',
    play: 'M8 5v14l11-7z',
    pause: 'M6 19h4V5H6v14zm8-14v14h4V5h-4z',
    next: 'M6 18l8.5-6L6 6v12zM16 6v12h2V6h-2z',
    repeat: 'M7 7h10v3l4-4-4-4v3H5v6h2V7zm10 10H7v-3l-4 4 4 4v-3h12v-6h-2v4z',
    repeatOne: 'M7 7h10v3l4-4-4-4v3H5v6h2V7zm10 10H7v-3l-4 4 4 4v-3h12v-6h-2v4zm-4-2V9h-1l-2 1v1h1.5v4H13z',
    radio: 'M7.76 16.24C6.67 15.16 6 13.66 6 12s.67-3.16 1.76-4.24l1.42 1.42C8.45 9.9 8 10.9 8 12c0 1.1.45 2.1 1.17 2.83l-1.41 1.41zm8.48 0C17.33 15.16 18 13.66 18 12s-.67-3.16-1.76-4.24l-1.42 1.42C15.55 9.9 16 10.9 16 12c0 1.1-.45 2.1-1.17 2.83l1.41 1.41zM12 10c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm8 2c0 2.21-.9 4.21-2.35 5.65l1.42 1.42C20.88 17.26 22 14.76 22 12s-1.12-5.26-2.93-7.07l-1.42 1.42A7.94 7.94 0 0 1 20 12zM6.35 6.35 4.93 4.93C3.12 6.74 2 9.24 2 12s1.12 5.26 2.93 7.07l1.42-1.42C4.9 16.21 4 14.21 4 12s.9-4.21 2.35-5.65z',
    mic: 'M12 14c1.66 0 2.99-1.34 2.99-3L15 5c0-1.66-1.34-3-3-3S9 3.34 9 5v6c0 1.66 1.34 3 3 3zm5.3-3c0 3-2.54 5.1-5.3 5.1S6.7 14 6.7 11H5c0 3.41 2.72 6.23 6 6.72V21h2v-3.28c3.28-.48 6-3.3 6-6.72h-1.7z',
    queue: 'M15 6H3v2h12V6zm0 4H3v2h12v-2zM3 16h8v-2H3v2zM17 6v8.18c-.31-.11-.65-.18-1-.18-1.66 0-3 1.34-3 3s1.34 3 3 3 3-1.34 3-3V8h3V6h-5z',
    queueNext: 'M19 9H2v2h17V9zm0-4H2v2h17V5zM2 15h13v-2H2v2zm15-2v6l5-3-5-3z',
    playlistAdd: 'M14 10H3v2h11v-2zm0-4H3v2h11V6zm4 8v-4h-2v4h-4v2h4v4h2v-4h4v-2h-4zM3 16h7v-2H3v2z',
    volume: 'M3 9v6h4l5 5V4L7 9H3zm13.5 3A4.5 4.5 0 0 0 14 7.97v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z',
    volumeOff: 'M16.5 12A4.5 4.5 0 0 0 14 7.97v2.21l2.45 2.45c.03-.2.05-.41.05-.63zm2.5 0c0 .94-.2 1.82-.54 2.64l1.51 1.51A8.796 8.796 0 0 0 21 12c0-4.28-2.99-7.86-7-8.77v2.06c2.89.86 5 3.54 5 6.71zM4.27 3 3 4.27 7.73 9H3v6h4l5 5v-6.73l4.25 4.25c-.67.52-1.42.93-2.25 1.18v2.06a8.99 8.99 0 0 0 3.69-1.81L19.73 21 21 19.73l-9-9L4.27 3zM12 4 9.91 6.09 12 8.18V4z',
    more: 'M6 10c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm12 0c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm-6 0c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2z',
    check: 'M9 16.17 4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z',
    trash: 'M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z',
    share: 'M18 16.08c-.76 0-1.44.3-1.96.77L8.91 12.7c.05-.23.09-.46.09-.7s-.04-.47-.09-.7l7.05-4.11c.54.5 1.25.81 2.04.81 1.66 0 3-1.34 3-3s-1.34-3-3-3-3 1.34-3 3c0 .24.04.47.09.7L8.04 9.81C7.5 9.31 6.79 9 6 9c-1.66 0-3 1.34-3 3s1.34 3 3 3c.79 0 1.5-.31 2.04-.81l7.12 4.16c-.05.21-.08.43-.08.65 0 1.61 1.31 2.92 2.92 2.92s2.92-1.31 2.92-2.92-1.31-2.92-2.92-2.92z',
    edit: 'M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a1 1 0 0 0 0-1.41l-2.34-2.34a1 1 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z',
    copy: 'M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z',
    album: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 14.5c-2.49 0-4.5-2.01-4.5-4.5S9.51 7.5 12 7.5s4.5 2.01 4.5 4.5-2.01 4.5-4.5 4.5zm0-5.5c-.55 0-1 .45-1 1s.45 1 1 1 1-.45 1-1-.45-1-1-1z',
    artist: 'M12 12c2.21 0 4-1.79 4-4s-1.79-4-4-4-4 1.79-4 4 1.79 4 4 4zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z',
    music: 'M12 3v10.55c-.59-.34-1.27-.55-2-.55-2.21 0-4 1.79-4 4s1.79 4 4 4 4-1.79 4-4V7h4V3h-6z',
    time: 'M11.99 2C6.47 2 2 6.48 2 12s4.47 10 9.99 10C17.52 22 22 17.52 22 12S17.52 2 11.99 2zM12 20c-4.42 0-8-3.58-8-8s3.58-8 8-8 8 3.58 8 8-3.58 8-8 8zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z',
    upload: 'M9 16h6v-6h4l-7-7-7 7h4zm-4 2h14v2H5z',
    link: 'M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1zM8 13h8v-2H8v2zm9-6h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z',
    saved: 'M17 3H7c-1.1 0-2 .9-2 2v16l7-3 7 3V5c0-1.1-.9-2-2-2z',
    save: 'M17 3H7c-1.1 0-1.99.9-1.99 2L5 21l7-3 7 3V5c0-1.1-.9-2-2-2zm0 15-5-2.18L7 18V5h10v13z',
    ban: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zM4 12c0-4.42 3.58-8 8-8 1.85 0 3.55.63 4.9 1.69L5.69 16.9A7.902 7.902 0 0 1 4 12zm8 8c-1.85 0-3.55-.63-4.9-1.69L18.31 7.1A7.902 7.902 0 0 1 20 12c0 4.42-3.58 8-8 8z',
    refresh: 'M17.65 6.35A7.958 7.958 0 0 0 12 4c-4.42 0-7.99 3.58-7.99 8s3.57 8 7.99 8c3.73 0 6.84-2.55 7.73-6h-2.08A5.99 5.99 0 0 1 12 18c-3.31 0-6-2.69-6-6s2.69-6 6-6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z',
    globe: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-1 17.93c-3.95-.49-7-3.85-7-7.93 0-.62.08-1.21.21-1.79L9 15v1c0 1.1.9 2 2 2v1.93zm6.9-2.54c-.26-.81-1-1.39-1.9-1.39h-1v-3c0-.55-.45-1-1-1H8v-2h2c.55 0 1-.45 1-1V7h2c1.1 0 2-.9 2-2v-.41c2.93 1.19 5 4.06 5 7.41 0 2.08-.8 3.97-2.1 5.39z',
    lock: 'M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z',
    export: 'M17 7l-1.41 1.41L18.17 11H8v2h10.17l-2.58 2.58L17 17l5-5zM4 5h8V3H4c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h8v-2H4V5z',
    person: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 4c1.93 0 3.5 1.57 3.5 3.5S13.93 13 12 13s-3.5-1.57-3.5-3.5S10.07 6 12 6zm0 14c-2.03 0-4.43-.82-6.14-2.88a9.947 9.947 0 0 1 12.28 0C16.43 19.18 14.03 20 12 20z',
    logout: 'M10.09 15.59 11.5 17l5-5-5-5-1.41 1.41L12.67 11H3v2h9.67l-2.58 2.59zM19 3H5a2 2 0 0 0-2 2v4h2V5h14v14H5v-4H3v4a2 2 0 0 0 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2z',
    graph: 'M3.5 18.49l6-6.01 4 4L22 6.92l-1.41-1.41-7.09 7.97-4-4L2 16.99z',
    down: 'M16.59 8.59 12 13.17 7.41 8.59 6 10l6 6 6-6z',
    openInFull: 'M21 11V3h-8l3.29 3.29-10 10L3 13v8h8l-3.29-3.29 10-10z',
    fullscreen: 'M7 14H5v5h5v-2H7v-3zm-2-4h2V7h3V5H5v5zm12 7h-3v2h5v-5h-2v3zM14 5v2h3v3h2V5h-5z',
    fullscreenExit: 'M5 16h3v3h2v-5H5v2zm3-8H5v2h5V5H8v3zm6 11h2v-3h3v-2h-5v5zm2-11V5h-2v5h5V8h-3z',
    palette: 'M12 2C6.49 2 2 6.49 2 12s4.49 10 10 10a2.5 2.5 0 0 0 2.5-2.5c0-.61-.23-1.2-.64-1.67a.528.528 0 0 1-.13-.33c0-.28.22-.5.5-.5H16c3.31 0 6-2.69 6-6 0-4.96-4.49-9-10-9zm5.5 11c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm-3-4c-.83 0-1.5-.67-1.5-1.5S13.67 6 14.5 6s1.5.67 1.5 1.5S15.33 9 14.5 9zM5 11.5c0-.83.67-1.5 1.5-1.5s1.5.67 1.5 1.5S7.33 13 6.5 13 5 12.33 5 11.5zm6-4c0 .83-.67 1.5-1.5 1.5S8 8.33 8 7.5 8.67 6 9.5 6s1.5.67 1.5 1.5z',
  };
  R.icon = (name, cls = '') => `<i class="ic ${cls}"><svg viewBox="0 0 24 24"><path d="${ICONS[name] || ICONS.music}"/></svg></i>`;
  const hydrateIcons = (root = document) => {
    root.querySelectorAll('i.ic:not([data-h])').forEach((i) => {
      const name = i.textContent.trim();
      if (ICONS[name]) i.innerHTML = `<svg viewBox="0 0 24 24"><path d="${ICONS[name]}"/></svg>`;
      i.dataset.h = '1';
    });
  };
  R.setIcon = (btn, name) => {
    const i = btn.querySelector('i.ic');
    if (i) i.innerHTML = `<svg viewBox="0 0 24 24"><path d="${ICONS[name]}"/></svg>`;
  };

  // ------------------------------------------------------------------ helpers
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => [...el.querySelectorAll(s)];
  R.$ = $;
  R.$$ = $$;
  R.esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
  const esc = R.esc;
  R.h = (html) => {
    const t = document.createElement('template');
    t.innerHTML = html.trim();
    const el = t.content.firstElementChild;
    hydrateIcons(t.content);
    return el;
  };
  R.fmt = (s) => {
    if (s == null || isNaN(s)) return '';
    s = Math.floor(s);
    const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60;
    return h ? `${h}:${String(m).padStart(2, '0')}:${String(sec).padStart(2, '0')}` : `${m}:${String(sec).padStart(2, '0')}`;
  };
  R.fmtLong = (s) => {
    if (!s) return '';
    const h = Math.floor(s / 3600), m = Math.round((s % 3600) / 60);
    return h ? `${h} hr ${m} min` : `${m} min`;
  };
  R.plural = (n, w) => `${n} ${w}${n === 1 ? '' : 's'}`;
  R.debounce = (fn, ms) => {
    let t;
    return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); };
  };
  R.artistNames = (t) => (t.artists || []).map((a) => a.name).join(', ');
  R.hashColor = (s) => {
    let h = 0;
    for (const c of String(s || '')) h = (h * 31 + c.charCodeAt(0)) | 0;
    return `hsl(${Math.abs(h) % 360}, 45%, 32%)`;
  };
  R.sameTrack = (a, b) => !!a && !!b && ((a.videoId && a.videoId === b.videoId) || (a.itemId && b.itemId && a.itemId.replace(/-/g, '') === b.itemId.replace(/-/g, '')));
  R.normId = (g) => (g || '').replace(/-/g, '').toLowerCase();

  // ------------------------------------------------------------------ auth & api
  const basePath = location.pathname.replace(/\/Resonance\/App\/?.*$/i, '');
  R.server = location.origin + basePath;
  const deviceId = localStorage.getItem('resonance_device') || (() => {
    const id = 'res-' + Math.random().toString(36).slice(2) + Date.now().toString(36);
    localStorage.setItem('resonance_device', id);
    return id;
  })();
  R.auth = null;

  function findAuth() {
    try {
      const own = JSON.parse(localStorage.getItem('resonance_auth') || 'null');
      if (own?.token) return own;
    } catch { /* ignore */ }
    try {
      const creds = JSON.parse(localStorage.getItem('jellyfin_credentials') || 'null');
      const servers = (creds?.Servers || []).filter((s) => s.AccessToken && s.UserId);
      const norm = (u) => (u || '').replace(/\/+$/, '').toLowerCase();
      const here = norm(R.server);
      const s = servers.find((x) => [x.ManualAddress, x.LocalAddress, x.RemoteAddress].some((a) => a && norm(a) === here))
        || servers.find((x) => [x.ManualAddress, x.LocalAddress, x.RemoteAddress].some((a) => a && here.startsWith(norm(a))))
        || servers.sort((a, b) => (b.DateLastAccessed || 0) - (a.DateLastAccessed || 0))[0];
      if (s) return { token: s.AccessToken, userId: s.UserId };
    } catch { /* ignore */ }
    return null;
  }

  // Client stays "Resonance": the plugin's scrobbler knows this player's Jellyfin sessions by it (JellyfinPlaybackRecorder)
  const authHeader = (token) => `MediaBrowser Client="Resonance", Device="${navigator.userAgent.includes('Mobile') ? 'Mobile' : 'Browser'}", DeviceId="${deviceId}", Version="1.0.0"${token ? `, Token="${token}"` : ''}`;

  R.url = (path) => {
    if (!path) return '';
    if (/^(https?:|data:|blob:)/i.test(path)) return path;
    return R.server + '/' + path.replace(/^\/+/, '');
  };
  R.img = (path) => (path ? R.url(path) : '');
  // a Jellyfin user's profile picture, or their initial when they have none (or it fails to load)
  R.avatar = (u, size = 36) => {
    const initial = esc(((u?.name || '?').trim()[0] || '?').toUpperCase());
    const img = u?.imageTag
      ? `<img src="${R.url(`UserImage?userId=${encodeURIComponent(R.normId(u.id))}&tag=${encodeURIComponent(u.imageTag)}&maxHeight=${size * 2}&quality=90`)}" alt="">`
      : '';
    return `<div class="avatar" style="width:${size}px;height:${size}px;font-size:${Math.round(size * 0.42)}px">${initial}${img}</div>`;
  };
  R.mediaUrl = (path) => {
    const u = R.url(path);
    // streaming songs use signed URLs that need no token
    if (!u.startsWith(R.server) || /^\/?Resonance\/Stream\//.test(path)) return u;
    // Jellyfin only reads the legacy api_key parameter when legacy authorization is enabled; ApiKey always works
    return u + (u.includes('?') ? '&' : '?') + 'ApiKey=' + encodeURIComponent(R.auth?.token || '') + (path.startsWith('Audio/') ? '&DeviceId=' + encodeURIComponent(deviceId) + (R.auth?.userId ? '&UserId=' + encodeURIComponent(R.auth.userId) : '') : '');
  };

  R.authHeader = () => authHeader(R.auth?.token);
  R.api = async (path, opts = {}) => {
    const headers = { Authorization: authHeader(R.auth?.token) };
    let body = opts.body;
    if (body && !(body instanceof FormData) && typeof body !== 'string') {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(body);
    }
    const res = await fetch(R.url(path.startsWith('Resonance/') ? path : 'Resonance/' + path), {
      method: opts.method || (body ? 'POST' : 'GET'),
      headers,
      body,
      signal: opts.signal,
      keepalive: !!opts.keepalive,
    });
    if (res.status === 401) {
      showLogin();
      throw new Error('Please sign in again');
    }
    if (!res.ok) {
      let msg = res.statusText || 'Request failed';
      try { const j = await res.json(); msg = j.error || j.title || j.message || msg; } catch { /* ignore */ }
      const err = new Error(msg);
      err.status = res.status;
      throw err;
    }
    if (opts.raw) return res;
    if (res.status === 204) return null;
    const ct = res.headers.get('content-type') || '';
    return ct.includes('json') ? res.json() : res.text();
  };

  function showLogin() {
    $('#app').classList.add('hidden');
    $('#login').classList.remove('hidden');
    $('#login-user').focus();
  }

  $('#login-form').addEventListener('submit', async (e) => {
    e.preventDefault();
    $('#login-error').textContent = '';
    try {
      const res = await fetch(R.url('Users/AuthenticateByName'), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Authorization: authHeader() },
        body: JSON.stringify({ Username: $('#login-user').value, Pw: $('#login-pass').value }),
      });
      if (!res.ok) throw new Error(res.status === 401 ? 'Incorrect username or password' : 'Sign in failed');
      const j = await res.json();
      R.auth = { token: j.AccessToken, userId: j.User.Id };
      localStorage.setItem('resonance_auth', JSON.stringify(R.auth));
      $('#login').classList.add('hidden');
      start();
    } catch (err) {
      $('#login-error').textContent = err.message;
    }
  });

  R.logout = async () => {
    try { await fetch(R.url('Sessions/Logout'), { method: 'POST', headers: { Authorization: authHeader(R.auth?.token) } }); } catch { /* ignore */ }
    localStorage.removeItem('resonance_auth');
    R.player.stop();
    R.auth = null;
    showLogin();
  };

  // ------------------------------------------------------------------ toasts, menus, modals
  R.toast = (msg, kind = '') => {
    const t = R.h(`<div class="toast ${kind}">${esc(msg)}</div>`);
    const box = $('#toasts');
    if (box.lastElementChild?.textContent === msg) return;
    while (box.children.length >= 3) box.firstElementChild.remove();
    box.appendChild(t);
    setTimeout(() => t.remove(), kind === 'err' ? 6000 : 3000);
  };
  R.fail = (err) => {
    console.error(err);
    R.toast(err?.message || String(err), 'err');
  };

  /** Which Resonance app this is, for scrobble sources ("web", or what a native shell sets). */
  R.client = /^[a-z0-9_-]{1,32}$/i.test(window.ResonanceNative?.client || '') ? window.ResonanceNative.client : 'web';
  R.isMobile = () => matchMedia('(max-width: 800px)').matches;

  // Overlays on phones (sheets, dialogs, the full-screen player) each get a history entry, so the system Back
  // button or gesture closes them instead of leaving the page. Each entry carries the overlay's id; on popstate
  // every overlay above the entry we landed on closes.
  const overlays = [];
  let overlaySeq = 0, backPending = false;
  const afterBack = [];
  R.pushOverlay = (close) => {
    const o = { id: ++overlaySeq, close };
    overlays.push(o);
    const push = () => history.pushState({ ...(history.state || {}), ov: o.id }, '');
    if (backPending) afterBack.push(push); else push();
    return o.id;
  };
  /** Forget an overlay that the UI closed itself, and step back over its history entry. */
  R.dropOverlay = (id) => {
    const i = overlays.findIndex((o) => o.id === id);
    if (i < 0) return;
    overlays.splice(i, 1);
    if (history.state?.ov === id && !backPending) { backPending = true; history.back(); }
  };
  window.addEventListener('popstate', (e) => {
    if (backPending) {
      backPending = false;
      afterBack.splice(0).forEach((f) => f());
      return;
    }
    const at = e.state?.ov || 0;
    for (let i = overlays.length - 1; i >= 0; i--) {
      if (overlays[i].id > at) overlays.splice(i, 1)[0].close();
    }
  });

  /** Lets a sheet be dragged down to dismiss it. `canStart(e)` decides whether a touch may begin a drag. */
  R.dragToDismiss = (el, onDismiss, canStart = () => true) => {
    let y0 = null, x0 = 0, dy = 0, t0 = 0, active = false;
    el.addEventListener('touchstart', (e) => {
      if (e.touches.length !== 1 || !canStart(e)) { y0 = null; return; }
      y0 = e.touches[0].clientY; x0 = e.touches[0].clientX; dy = 0; t0 = Date.now(); active = false;
    }, { passive: true });
    el.addEventListener('touchmove', (e) => {
      if (y0 == null) return;
      const ny = e.touches[0].clientY - y0, nx = e.touches[0].clientX - x0;
      if (!active) {
        if (Math.abs(nx) > Math.abs(ny) || ny < 8) { if (Math.abs(nx) > 10 || ny < -8) y0 = null; return; }
        active = true;
        el.classList.add('dragging');
      }
      dy = Math.max(0, ny);
      el.style.transform = `translateY(${dy}px)`;
      if (e.cancelable) e.preventDefault();
    }, { passive: false });
    el.addEventListener('touchend', () => {
      if (!active) { y0 = null; return; }
      el.classList.remove('dragging');
      const fast = dy / Math.max(1, Date.now() - t0) > 0.6;
      el.style.transform = '';
      if (dy > Math.min(160, el.offsetHeight * 0.3) || (fast && dy > 40)) onDismiss();
      y0 = null; active = false;
    });
  };

  const menuEl = $('#menu');
  const scrim = $('#scrim');
  let menuOverlay = 0;
  R.closeMenu = () => {
    if (menuEl.classList.contains('hidden')) return;
    menuEl.classList.add('hidden');
    menuEl.innerHTML = '';
    scrim.classList.add('hidden');
    if (menuOverlay) { const id = menuOverlay; menuOverlay = 0; R.dropOverlay(id); }
  };
  /** items: [{label, icon, action, disabled} | '-' | {html} | {search: placeholder, onInput}] */
  R.menu = (anchor, items) => {
    const sheet = R.isMobile();
    menuEl.innerHTML = sheet ? '<div class="sheet-handle"></div>' : '';
    menuEl.classList.toggle('sheet', sheet);
    for (const it of items) {
      if (!it) continue;
      if (it === '-') { if (menuEl.lastElementChild && menuEl.lastElementChild.tagName !== 'HR' && !menuEl.lastElementChild.classList.contains('sheet-handle')) menuEl.appendChild(document.createElement('hr')); continue; }
      if (it.html) { if (it.html !== true) menuEl.appendChild(R.h(`<div class="menu-head">${it.html}</div>`)); continue; }
      if (it.search) {
        const box = R.h(`<div class="menu-search"><input placeholder="${esc(it.search)}"></div>`);
        box.querySelector('input').addEventListener('input', (e) => it.onInput(e.target.value));
        menuEl.appendChild(box);
        if (!sheet) setTimeout(() => box.querySelector('input').focus(), 0);
        continue;
      }
      const b = R.h(`<button ${it.disabled ? 'disabled' : ''}>${it.icon ? R.icon(it.icon) : ''}<span>${esc(it.label)}</span></button>`);
      if (it.hidden) b.classList.add('hidden');
      b.dataset.label = it.label.toLowerCase();
      b.addEventListener('click', async (e) => {
        e.stopPropagation();
        if (!it.keepOpen) R.closeMenu();
        try { await it.action(e); } catch (err) { R.fail(err); }
      });
      menuEl.appendChild(b);
    }
    if (menuEl.lastElementChild?.tagName === 'HR') menuEl.lastElementChild.remove();
    menuEl.classList.remove('hidden');
    menuEl.scrollTop = 0;
    menuEl._scroll = $('#main').scrollTop;
    // the click that opened the menu is still bubbling up to the document; don't let it close the menu again
    menuEl._opening = true;
    setTimeout(() => { menuEl._opening = false; }, 0);
    if (sheet) {
      scrim.classList.remove('hidden');
      if (!menuOverlay) menuOverlay = R.pushOverlay(() => { menuOverlay = 0; R.closeMenu(); });
      return;
    }
    let x, y;
    if (anchor instanceof MouseEvent) { x = anchor.clientX; y = anchor.clientY; } else {
      const r = anchor.getBoundingClientRect();
      x = r.left; y = r.bottom + 4;
    }
    const mw = menuEl.offsetWidth, mh = menuEl.offsetHeight;
    menuEl.style.left = Math.max(8, Math.min(x, innerWidth - mw - 8)) + 'px';
    menuEl.style.top = Math.max(8, y + mh > innerHeight - 8 ? y - mh : y) + 'px';
  };
  R.dragToDismiss(menuEl, () => R.closeMenu(), () => menuEl.classList.contains('sheet') && menuEl.scrollTop <= 0);
  document.addEventListener('click', (e) => { if (!menuEl._opening && !menuEl.contains(e.target)) R.closeMenu(); });
  document.addEventListener('keydown', (e) => {
    if (e.key !== 'Escape') return;
    // close the topmost thing only
    if (!menuEl.classList.contains('hidden')) R.closeMenu();
    else if ($('#modal-root .modal-back')) R.closeModal();
    else if (document.body.classList.contains('immersive-open')) R.immersive.close();
  });
  $('#main').addEventListener('scroll', () => { if (!menuEl.classList.contains('sheet') && Math.abs($('#main').scrollTop - (menuEl._scroll ?? 0)) > 40) R.closeMenu(); }, { passive: true });

  R.modal = (html, { wide = false, onClose } = {}) => {
    R.closeModal();
    const back = R.h(`<div class="modal-back"><div class="modal ${wide ? 'wide' : ''}">${html}</div></div>`);
    back.addEventListener('mousedown', (e) => { if (e.target === back) R.closeModal(); });
    back._onClose = onClose;
    $('#modal-root').appendChild(back);
    hydrateIcons(back);
    if (R.isMobile()) back._ov = R.pushOverlay(() => { back._ov = 0; R.closeModal(); });
    const first = back.querySelector('input:not([type=checkbox]), textarea');
    if (first) setTimeout(() => first.focus(), 0);
    return back.querySelector('.modal');
  };
  R.closeModal = () => {
    const back = $('#modal-root .modal-back');
    if (!back) return;
    back.remove();
    if (back._ov) R.dropOverlay(back._ov);
    back._onClose?.();
  };
  R.prompt = (title, { value = '', label = '', placeholder = '', ok = 'Save', textarea = false } = {}) => new Promise((resolve) => {
    const m = R.modal(`<h2>${esc(title)}</h2><form><div class="field">${label ? `<label>${esc(label)}</label>` : ''}${textarea ? `<textarea placeholder="${esc(placeholder)}">${esc(value)}</textarea>` : `<input value="${esc(value)}" placeholder="${esc(placeholder)}">`}</div><div class="actions"><button type="button" class="btn" data-x>Cancel</button><button class="btn white">${esc(ok)}</button></div></form>`, { onClose: () => resolve(null) });
    const f = m.querySelector('form');
    m.querySelector('[data-x]').onclick = () => R.closeModal();
    f.onsubmit = (e) => {
      e.preventDefault();
      const v = f.querySelector('input,textarea').value;
      m.parentElement._onClose = null;
      R.closeModal();
      resolve(v);
    };
  });
  R.confirm = (title, text, ok = 'Delete') => new Promise((resolve) => {
    const m = R.modal(`<h2>${esc(title)}</h2><p class="muted">${esc(text)}</p><div class="actions"><button class="btn" data-x>Cancel</button><button class="btn primary" data-ok>${esc(ok)}</button></div>`, { onClose: () => resolve(false) });
    m.querySelector('[data-x]').onclick = () => R.closeModal();
    m.querySelector('[data-ok]').onclick = () => { m.parentElement._onClose = null; R.closeModal(); resolve(true); };
  });

  // ------------------------------------------------------------------ colour: artwork seeds and the M3 theme
  // sRGB <-> OKLCH (Björn Ottosson's OKLab)
  const lin = (c) => { c /= 255; return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4; };
  const unlin = (c) => Math.round(255 * Math.min(1, Math.max(0, c <= 0.0031308 ? 12.92 * c : 1.055 * c ** (1 / 2.4) - 0.055)));
  const toOklab = (r, g, b) => {
    r = lin(r); g = lin(g); b = lin(b);
    const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
    const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
    const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
    return [0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s, 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s, 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s];
  };
  const oklchToRgb = (L, C, H) => {
    const a = C * Math.cos((H * Math.PI) / 180), b = C * Math.sin((H * Math.PI) / 180);
    const l = (L + 0.3963377774 * a + 0.2158037573 * b) ** 3, m = (L - 0.1055613458 * a - 0.0638541728 * b) ** 3, s = (L - 0.0894841775 * a - 1.291485548 * b) ** 3;
    return [unlin(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s), unlin(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s), unlin(-0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s)];
  };
  const hashHue = (s) => { let h = 0; for (const c of String(s || '')) h = (h * 31 + c.charCodeAt(0)) | 0; return Math.abs(h) % 360; };

  /** A generated cover for songs without artwork: a note on a gradient in a hue picked from the title. */
  R.placeholderArt = (key) => {
    const h = hashHue(key);
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120"><defs><linearGradient id="g" x2="1" y2="1"><stop offset="0" stop-color="oklch(0.55 0.12 ${h})"/><stop offset="1" stop-color="oklch(0.3 0.08 ${(h + 50) % 360})"/></linearGradient></defs><rect width="120" height="120" fill="url(#g)"/><path transform="translate(36 36) scale(2)" fill="rgba(255,255,255,.85)" d="${ICONS.music}"/></svg>`;
    return 'data:image/svg+xml,' + encodeURIComponent(svg);
  };
  const artFor = (t) => (t ? (t.thumbnail ? R.img(t.thumbnail) : R.placeholderArt(t.title)) : '');

  /** The dominant colour of a picture as { h, c } in OKLCH, weighted towards its most colourful pixels; null if unreadable. */
  const seedCache = new Map();
  R.artSeed = (url) => {
    if (!url) return Promise.resolve(null);
    if (seedCache.has(url)) return seedCache.get(url);
    const p = new Promise((resolve) => {
      const img = new Image();
      img.crossOrigin = 'anonymous';
      img.onload = () => {
        try {
          const c = document.createElement('canvas');
          c.width = c.height = 24;
          const ctx = c.getContext('2d', { willReadFrequently: true });
          ctx.drawImage(img, 0, 0, 24, 24);
          const d = ctx.getImageData(0, 0, 24, 24).data;
          let sa = 0, sb = 0, sc = 0, n = 0;
          for (let i = 0; i < d.length; i += 4) {
            const [L, a, b] = toOklab(d[i], d[i + 1], d[i + 2]);
            const ch = Math.hypot(a, b);
            if (L < 0.12 || L > 0.97) continue; // near-black and near-white say nothing about the hue
            const w = ch * ch + 0.0004;
            sa += a * w; sb += b * w; sc += ch * w; n += w;
          }
          if (!n) return resolve({ h: 0, c: 0 });
          resolve({ h: ((Math.atan2(sb, sa) * 180) / Math.PI + 360) % 360, c: sc / n });
        } catch { resolve(null); } // tainted canvas
      };
      img.onerror = () => resolve(null);
      img.src = R.img(url);
    });
    seedCache.set(url, p);
    if (seedCache.size > 300) seedCache.delete(seedCache.keys().next().value);
    return p;
  };

  // the header colour is shared with the page (so the action bar under the header continues its gradient)
  R.headerColor = (el, color) => {
    el.style.setProperty('--hdr', color);
    const share = () => el.parentElement?.style.setProperty('--hdr', color);
    if (el.parentElement) share(); else requestAnimationFrame(share);
  };
  // page-header tint from artwork, as a tone of the picture's own hue
  R.tint = (url, el) => {
    const set = (h, c) => R.headerColor(el, `oklch(0.42 ${Math.min(0.13, c).toFixed(3)} ${h.toFixed(1)})`);
    set(hashHue(url), 0.08);
    R.artSeed(url).then((s) => { if (s) set(s.h, s.c * 1.2); });
  };

  // ------------------------------------------------------------------ themes
  // Most themes are a dark M3 tonal scheme generated from one seed colour (see app.css); "Artwork" takes the seed from
  // the cover of the song that's playing, like Material You's dynamic colour. "Skyline" is a different style, the
  // original look of aquahuskywx.me: square translucent panels over greyscale photos tinted by one accent colour taken
  // from that site's sky palette. "wave.form" (the default) is the look of the wave.form apps: ink black, warm paper
  // text and one signal colour, set in Nexys Sans, with the floating chrome drawn as liquid glass.
  const DEFAULT_SEED = { h: 152, c: 0.15 };
  R.THEMES = [
    { id: 'waveform', name: 'wave.form', desc: 'Ink, paper and one signal colour, under liquid glass', style: 'waveform', seed: { h: 38, c: 0.19 } },
    { id: 'artwork', name: 'Artwork', desc: 'Colours from the cover of what’s playing', dynamic: true },
    { id: 'classic', name: 'Classic', desc: 'The original green', seed: DEFAULT_SEED },
    { id: 'ocean', name: 'Ocean', seed: { h: 240, c: 0.14 } },
    { id: 'violet', name: 'Violet', seed: { h: 295, c: 0.15 } },
    { id: 'rose', name: 'Rose', seed: { h: 355, c: 0.15 } },
    { id: 'ember', name: 'Ember', seed: { h: 42, c: 0.16 } },
    { id: 'gold', name: 'Gold', seed: { h: 85, c: 0.13 } },
    { id: 'mono', name: 'Mono', desc: 'Black and white', seed: { h: 250, c: 0 } },
    { id: 'custom', name: 'Custom', desc: 'Make it yours', custom: true, seed: { h: 310, c: 0.17 } },
    { id: 'skyline', name: 'Skyline', desc: 'Square glass over photos, from aquahuskywx.me', style: 'skyline', seed: { h: 50, c: 0.17 } },
  ];
  // aquahuskywx.me's sky colours (lib/theme-utils.ts there), offered as Skyline's accent
  R.SKY_ACCENTS = [
    { id: 'hot', name: 'Heat', rgb: [255, 120, 40] },
    { id: 'sunset', name: 'Sunset', rgb: [255, 90, 20] },
    { id: 'clear_day', name: 'Clear day', rgb: [255, 200, 60] },
    { id: 'sunrise', name: 'Sunrise', rgb: [255, 105, 150] },
    { id: 'thunderstorm', name: 'Thunderstorm', rgb: [138, 100, 255] },
    { id: 'clear_night', name: 'Clear night', rgb: [80, 120, 220] },
    { id: 'partly_cloudy', name: 'Partly cloudy', rgb: [100, 180, 255] },
    { id: 'windy', name: 'Windy', rgb: [100, 200, 180] },
    { id: 'snow', name: 'Snow', rgb: [180, 220, 255] },
    { id: 'fog', name: 'Fog', rgb: [160, 160, 180] },
  ];
  // wave.form's signal colours (the mockups' accent choices)
  R.WAVE_ACCENTS = [
    { id: 'signal', name: 'Signal orange', hex: '#FF6B3D' },
    { id: 'violet', name: 'Violet', hex: '#8B7CFF' },
    { id: 'mint', name: 'Mint', hex: '#3DDC97' },
    { id: 'gold', name: 'Gold', hex: '#F4C542' },
  ];
  const skyRgb = (id) => (R.SKY_ACCENTS.find((a) => a.id === id) || R.SKY_ACCENTS[0]).rgb;
  // "Time of day" walks the sky through the day the way the site follows the weather
  const skyNow = () => {
    const h = new Date().getHours() + new Date().getMinutes() / 60;
    return h >= 5 && h < 7.5 ? 'sunrise' : h >= 7.5 && h < 17 ? 'clear_day' : h >= 17 && h < 20 ? 'sunset' : 'clear_night';
  };
  const SKY_WALLPAPERS = 7;
  const rootEl = document.documentElement;
  const rootStyle = rootEl.style;
  const themeMeta = document.querySelector('meta[name=theme-color]');
  const loadPrefs = () => {
    try {
      const p = JSON.parse(localStorage.getItem('resonance_appearance') || 'null');
      if (p?.theme === 'aquahuskywx') return { ...p, theme: 'skyline' }; // renamed in 1.3
      if (p?.theme) return p;
    } catch { /* ignore */ }
    return { theme: localStorage.getItem('resonance_theme') === 'static' ? 'classic' : 'waveform' };
  };
  R.theme = { prefs: loadPrefs() };
  const themeDef = () => R.THEMES.find((t) => t.id === R.theme.prefs.theme) || R.THEMES[0];
  const applySeed = ({ h, c }) => {
    c = c < 0.02 ? 0.012 : Math.min(0.17, Math.max(0.06, c * 1.35)); // greyscale art gives a near-neutral scheme
    rootStyle.setProperty('--seed-h', h.toFixed(1));
    rootStyle.setProperty('--seed-c', c.toFixed(3));
    if (themeDef().style) return;
    const [r, g, b] = oklchToRgb(0.105, Math.min(c, 0.014), h);
    themeMeta?.setAttribute('content', `rgb(${r}, ${g}, ${b})`);
  };
  const cssUrl = (u) => 'url("' + String(u).replace(/["\\\n]/g, encodeURIComponent) + '")';
  const wallMode = () => R.theme.prefs.wallpaper || 'skyline';
  /**
   * Sets the wallpaper behind Skyline: one of the site's photos (a different one each day), the playing song's
   * artwork, the user's own photo, or nothing.
   */
  function applyWallpaper(t) {
    const mode = wallMode();
    let src = null, blur = '0px';
    if (mode === 'skyline') {
      const day = Math.floor((Date.now() - new Date().getTimezoneOffset() * 60000) / 864e5);
      src = `wallpapers/skyline-${(day % SKY_WALLPAPERS) + 1}.jpg`;
    } else if (mode === 'custom') src = localStorage.getItem('resonance_wallpaper');
    else if (mode === 'artwork' && t) { src = t.thumbnail ? R.img(t.thumbnail) : R.placeholderArt(t.title); blur = '18px'; }
    rootEl.dataset.wall = src ? mode : 'none';
    rootStyle.setProperty('--wallpaper', src ? cssUrl(src) : 'none');
    rootStyle.setProperty('--wall-blur', blur);
  }
  /** Sets Skyline's accent: a sky colour, the sky for this time of day, or a colour from the playing song's cover. */
  let accentFor = null, skyTimer = 0;
  const DEFAULT_ACCENT = '#ff7828';
  const hexRgb = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16) || 0; return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; };
  const customThemeSeed = () => {
    const [r, g, b] = hexRgb(R.theme.prefs.customColor || '#e58cff');
    const [, a, bb] = toOklab(r, g, b);
    return { h: (Math.atan2(bb, a) * 180 / Math.PI + 360) % 360, c: Math.min(0.2, Math.hypot(a, bb)) };
  };
  // Accent text and icons sit on near-black glass, so a custom colour too dark to read there is lifted (same hue)
  const readableAccent = (hex) => {
    const rgb = hexRgb(hex);
    const [L, a, b] = toOklab(...rgb);
    if (L >= 0.62) return rgb;
    return oklchToRgb(0.62, Math.hypot(a, b), (Math.atan2(b, a) * 180) / Math.PI);
  };
  function applyAccent(t) {
    const choice = R.theme.prefs.accent || 'hot';
    clearInterval(skyTimer);
    const set = ([r, g, b]) => {
      rootStyle.setProperty('--sky', `${Math.round(r)} ${Math.round(g)} ${Math.round(b)}`);
      const [, a, bb] = toOklab(r, g, b);
      rootStyle.setProperty('--seed-h', (((Math.atan2(bb, a) * 180) / Math.PI + 360) % 360).toFixed(1));
    };
    if (choice === 'custom') { accentFor = null; return set(readableAccent(R.theme.prefs.accentColor || DEFAULT_ACCENT)); }
    if (choice === 'sky') {
      accentFor = null;
      set(skyRgb(skyNow()));
      skyTimer = setInterval(() => set(skyRgb(skyNow())), 5 * 60000);
      return;
    }
    if (choice !== 'artwork') { accentFor = null; return set(skyRgb(choice)); }
    const url = t?.thumbnail || null;
    if (!url) { accentFor = null; return set(t ? oklchToRgb(0.76, 0.14, hashHue(t.title)) : skyRgb('hot')); }
    if (accentFor === url) return;
    accentFor = url;
    R.artSeed(url).then((sd) => {
      if (accentFor !== url) return;
      // a near-grey cover gives the site's fog grey rather than a muddy colour
      set(!sd || sd.c < 0.03 ? skyRgb('fog') : oklchToRgb(0.76, Math.min(0.19, Math.max(0.12, sd.c * 1.4)), sd.h));
    });
  }
  /** Sets wave.form's signal colour: one of its four, the user's own, or a colour from the playing song's cover. */
  let waveFor = null;
  function applyWaveAccent(t) {
    const choice = R.theme.prefs.waveAccent || 'signal';
    const set = ([r, g, b]) => {
      rootStyle.setProperty('--wf-accent', `${Math.round(r)} ${Math.round(g)} ${Math.round(b)}`);
      const [, a, bb] = toOklab(r, g, b);
      rootStyle.setProperty('--seed-h', (((Math.atan2(bb, a) * 180) / Math.PI + 360) % 360).toFixed(1));
    };
    const fixed = R.WAVE_ACCENTS.find((a) => a.id === choice);
    if (fixed) { waveFor = null; return set(hexRgb(fixed.hex)); }
    if (choice === 'custom') { waveFor = null; return set(readableAccent(R.theme.prefs.waveColor || R.WAVE_ACCENTS[0].hex)); }
    const url = t?.thumbnail || null;
    if (!url) { waveFor = null; return set(t ? oklchToRgb(0.72, 0.17, hashHue(t.title)) : hexRgb(R.WAVE_ACCENTS[0].hex)); }
    if (waveFor === url) return;
    waveFor = url;
    R.artSeed(url).then((sd) => {
      if (waveFor !== url) return;
      // a near-grey cover keeps the signal orange rather than a muddy colour
      set(!sd || sd.c < 0.03 ? hexRgb(R.WAVE_ACCENTS[0].hex) : oklchToRgb(0.72, Math.min(0.2, Math.max(0.13, sd.c * 1.4)), sd.h));
    });
  }
  let seedFor = null;
  R.theme.follow = (t) => {
    const def = themeDef();
    if (def.style === 'skyline') { applyWallpaper(t); applyAccent(t); }
    if (def.style === 'waveform') applyWaveAccent(t);
    if (!def.dynamic) {
      const seed = def.custom ? customThemeSeed() : def.seed;
      const key = def.custom ? `${def.id}:${R.theme.prefs.customColor || '#e58cff'}` : def.id;
      if (seedFor !== key) { seedFor = key; applySeed(seed); }
      return;
    }
    if (!t) { seedFor = null; return applySeed(DEFAULT_SEED); }
    const url = t.thumbnail || null;
    if (!url) { seedFor = null; return applySeed({ h: hashHue(t.title), c: 0.1 }); } // matches the placeholder cover
    if (seedFor === url) return;
    seedFor = url;
    R.artSeed(url).then((s) => { if (seedFor === url) applySeed(s || { h: hashHue(url), c: 0.1 }); });
  };
  const applyStyle = () => {
    const def = themeDef();
    if (def.style) rootEl.dataset.theme = def.style; else delete rootEl.dataset.theme;
    if (def.style !== 'skyline') { delete rootEl.dataset.wall; clearInterval(skyTimer); }
    if (def.style === 'skyline') themeMeta?.setAttribute('content', '#0a0d0f');
    if (def.style === 'waveform') themeMeta?.setAttribute('content', '#0C0C10');
  };
  R.theme.set = (prefs) => {
    R.theme.prefs = { ...R.theme.prefs, ...prefs };
    localStorage.setItem('resonance_appearance', JSON.stringify(R.theme.prefs));
    applyStyle();
    seedFor = accentFor = waveFor = null;
    R.theme.follow(R.player?.current());
    dispatchEvent(new Event('resonance-theme'));
  };
  applyStyle();
  applySeed(themeDef().custom ? customThemeSeed() : themeDef().seed || DEFAULT_SEED);
  if (themeDef().style === 'skyline') { applyWallpaper(null); applyAccent(null); }
  if (themeDef().style === 'waveform') applyWaveAccent(null);

  // Liquid glass (wave.form). Every browser gets frosted, lit glass from CSS alone; Chromium can also run an SVG filter
  // on what's behind an element (backdrop-filter: url()), so there the glass bends the content at its rim like a lens.
  // The lens map is two gradients (red: sideways, green: up and down) that stay neutral in the middle and push outward
  // near the edges; feImage stretches it to whatever element uses it.
  {
    const lensMap = (ex, ey) => {
      const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="200" height="200" preserveAspectRatio="none" viewBox="0 0 200 200"><defs>`
        + `<linearGradient id="x"><stop offset="0" stop-color="#000"/><stop offset="${ex}%" stop-color="#800000"/><stop offset="${100 - ex}%" stop-color="#800000"/><stop offset="1" stop-color="#f00"/></linearGradient>`
        + `<linearGradient id="y" x2="0" y2="1"><stop offset="0" stop-color="#000"/><stop offset="${ey}%" stop-color="#008000"/><stop offset="${100 - ey}%" stop-color="#008000"/><stop offset="1" stop-color="#0f0"/></linearGradient>`
        + `</defs><rect width="200" height="200" fill="url(#x)"/><rect width="200" height="200" fill="url(#y)" style="mix-blend-mode:screen"/></svg>`;
      return 'data:image/svg+xml,' + encodeURIComponent(svg);
    };
    const filter = (id, ex, ey, scale) => `<filter id="${id}" x="0" y="0" width="100%" height="100%" color-interpolation-filters="sRGB">`
      + `<feImage href="${lensMap(ex, ey)}" x="0" y="0" width="100%" height="100%" preserveAspectRatio="none" result="map"/>`
      + `<feGaussianBlur in="SourceGraphic" stdDeviation="1.2" result="soft"/>`
      + `<feDisplacementMap in="soft" in2="map" scale="${scale}" xChannelSelector="R" yChannelSelector="G" result="bent"/>`
      + `<feColorMatrix in="bent" type="saturate" values="1.7"/></filter>`;
    const defs = document.createElement('div');
    defs.setAttribute('aria-hidden', 'true');
    defs.style.cssText = 'position:absolute;width:0;height:0;overflow:hidden';
    // round buttons bend across a fifth of their width all round; capsules along their top and bottom, and at the ends
    defs.innerHTML = `<svg width="0" height="0">${filter('wf-lens', 22, 22, -36)}${filter('wf-lens-wide', 5, 28, -28)}</svg>`;
    document.body.prepend(defs);
    const chromium = navigator.userAgentData?.brands?.some((b) => b.brand === 'Chromium') ?? /Chrome\/\d/.test(navigator.userAgent);
    if (chromium && !matchMedia('(prefers-reduced-transparency: reduce)').matches) rootEl.dataset.glass = 'lens';
  }

  // Fluent's "Reveal" (Skyline, mouse only): borders light up as the pointer comes within reach, before it's over them,
  // and several nearby ones react at once. app.css draws it from --rx/--ry (pointer position) and --rp (0–1 nearness).
  {
    const SEL = '.card, .quick, .box, .theme-card, .pill, .btn:not(.white), .side-item, .panel, .main';
    const REACH = 120;
    const fine = matchMedia('(hover: hover) and (pointer: fine)');
    let x = 0, y = 0, raf = 0;
    const lit = new Set();
    const dim = (el) => { el.style.setProperty('--rp', '0'); lit.delete(el); };
    const frame = () => {
      raf = 0;
      const modal = document.querySelector('#modal-root .modal');
      const seen = new Set();
      for (const el of (modal || document).querySelectorAll(SEL)) {
        const r = el.getBoundingClientRect();
        if (!r.width) continue;
        const dx = Math.max(r.left - x, 0, x - r.right);
        const dy = Math.max(r.top - y, 0, y - r.bottom);
        const d = Math.hypot(dx, dy);
        if (d > REACH) continue;
        el.style.setProperty('--rx', `${x - r.left}px`);
        el.style.setProperty('--ry', `${y - r.top}px`);
        el.style.setProperty('--rp', (1 - d / REACH).toFixed(3));
        seen.add(el);
      }
      for (const el of lit) if (!seen.has(el)) dim(el);
      for (const el of seen) lit.add(el);
    };
    addEventListener('pointermove', (e) => {
      if (rootEl.dataset.theme !== 'skyline' || !fine.matches || e.pointerType !== 'mouse') return;
      x = e.clientX; y = e.clientY;
      raf ||= requestAnimationFrame(frame);
    }, { passive: true });
    document.addEventListener('pointerleave', () => [...lit].forEach(dim));
  }

  // ------------------------------------------------------------------ state
  R.state = { me: null, playlists: [], users: null };
  R.refreshPlaylists = async () => {
    try {
      R.state.playlists = await R.api('Playlists');
    } catch (e) { console.warn(e); }
    renderSidebar();
    return R.state.playlists;
  };
  R.editablePlaylists = () => R.state.playlists.filter((p) => p.canEdit);
  R.getUsers = async () => (R.state.users ||= await R.api('Users'));

  function renderSidebar() {
    const list = $('#side-playlists');
    const cur = location.hash;
    list.innerHTML = '';
    const liked = R.h(`<div class="side-item ${cur === '#/liked' ? 'active' : ''}"><div class="ph liked">${R.icon('heartFill')}</div><div><div class="t">Liked Songs</div><div class="s">Playlist</div></div></div>`);
    liked.onclick = () => R.go('#/liked');
    list.appendChild(liked);
    const saved = R.h(`<div class="side-item ${cur === '#/saved' ? 'active' : ''}"><div class="ph">${R.icon('saved')}</div><div><div class="t">Saved songs</div><div class="s">Streaming tracks in your library</div></div></div>`);
    saved.onclick = () => R.go('#/saved');
    list.appendChild(saved);
    for (const p of R.state.playlists) {
      const el = R.h(`<div class="side-item ${cur === '#/playlist/' + p.id ? 'active' : ''}">${p.thumbnail ? `<img loading="lazy" src="${esc(R.img(p.thumbnail))}" alt="">` : `<div class="ph" style="background:${R.hashColor(p.title)}">${R.icon('music')}</div>`}<div><div class="t">${esc(p.title)}</div><div class="s">Playlist • ${esc(p.author || '')}${p.isPublic ? ' • Public' : ''}</div></div></div>`);
      el.onclick = () => R.go('#/playlist/' + p.id);
      el.oncontextmenu = (e) => { e.preventDefault(); R.playlistMenu(e, p); };
      list.appendChild(el);
    }
  }
  R.renderSidebar = renderSidebar;

  // ------------------------------------------------------------------ router
  const routes = [];
  R.route = (pattern, fn) => routes.push({ re: new RegExp('^' + pattern.replace(/:(\w+)/g, '(?<$1>[^/?]+)') + '(?:\\?(?<qs>.*))?$'), fn });
  R.go = (hash) => {
    // wait until a sheet that just closed has stepped back over its history entry
    if (backPending) { afterBack.push(() => R.go(hash)); return; }
    R._fresh = true;
    if (location.hash === hash) return render();
    // leaving from inside an overlay (e.g. "Go to artist" in the full-screen player): close it and take its entry
    if (history.state?.ov) {
      overlays.splice(0).reverse().forEach((o) => o.close());
      location.replace(hash);
      return;
    }
    location.hash = hash;
  };
  document.addEventListener('click', (e) => { if (e.target.closest('a[href^="#"]')) R._fresh = true; }, true);
  const scrollPos = new Map();
  let lastHash = null;

  async function render() {
    if (!R.state.me) return;
    const hash = location.hash || '#/home';
    const fresh = R._fresh;
    R._fresh = false;
    if (lastHash) scrollPos.set(lastHash, $('#main').scrollTop);
    lastHash = hash;
    R.closeMenu();
    const path = hash.slice(1);
    const view = $('#view');
    const v = document.createElement('div');
    v.innerHTML = '<div class="loading"><div class="spinner"></div></div>';
    view.replaceChildren(v);
    $$('[data-nav]').forEach((a) => a.classList.toggle('active', hash.startsWith('#/' + a.dataset.nav)));
    const section = path.split(/[/?]/)[1] || 'home';
    const root = ['home', 'search', 'library'].includes(section);
    document.body.className = document.body.className.replace(/\broute-\S+/g, '').trim();
    document.body.classList.add('route-' + section);
    document.body.classList.toggle('root-page', root);
    // on phones the bottom bar also stands for the pages reached from Your Library
    const tab = root ? section : ['studio', 'blend', 'import', 'downloads', 'history', 'stats', 'liked', 'saved', 'playlist'].includes(section) ? 'library' : null;
    $$('#mobile-nav a').forEach((a) => a.classList.toggle('active', a.getAttribute('href') === '#/' + tab));
    setAppTitle(section === 'home' ? greeting() : section === 'search' ? 'Search' : section === 'library' ? 'Your Library' : '');
    $$('.side-item').forEach((el) => el.classList.remove('active'));
    for (const r of routes) {
      const m = r.re.exec(path);
      if (!m) continue;
      const params = Object.fromEntries(Object.entries(m.groups || {}).filter(([k]) => k !== 'qs').map(([k, val]) => [k, decodeURIComponent(val)]));
      const query = new URLSearchParams(m.groups?.qs || '');
      try {
        await r.fn(v, params, query);
      } catch (err) {
        if (v.isConnected) v.innerHTML = `<div class="empty"><h3>Something went wrong</h3><p>${esc(err.message)}</p><button class="btn" onclick="R.go(location.hash)">Try again</button></div>`;
        console.error(err);
      }
      hydrateIcons(v);
      if (!root) setAppTitle(v.querySelector('h1')?.textContent || '');
      const saved = scrollPos.get(hash);
      $('#main').scrollTop = saved && !fresh ? saved : 0;
      onMainScroll();
      renderSidebar();
      R.player.markPlaying();
      return;
    }
    v.innerHTML = '<div class="empty"><h3>Page not found</h3></div>';
  }
  window.addEventListener('hashchange', render);
  R.render = render;

  function greeting() {
    const h = new Date().getHours();
    return h < 5 ? 'Good evening' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening';
  }
  function setAppTitle(text) { $('#m-title').textContent = text; }
  // the app bar fills in once the page scrolls under it (and, on phones, shows the page's title)
  const topbar = $('#topbar');
  function onMainScroll() {
    const y = $('#main').scrollTop;
    const header = $('#view .page-header');
    const limit = header && document.body.classList.contains('root-page') === false ? header.offsetHeight - 80 : 8;
    topbar.classList.toggle('scrolled', y > Math.max(8, limit));
  }
  $('#main').addEventListener('scroll', onMainScroll, { passive: true });
  $('#m-back').onclick = () => (history.length > 1 ? history.back() : R.go('#/home'));

  // ------------------------------------------------------------------ cards & shelves
  R.cardHref = (c) => {
    switch (c.type) {
      case 'album': case 'single': return '#/album/' + encodeURIComponent(c.id);
      case 'artist': return '#/artist/' + encodeURIComponent(c.id);
      case 'playlist': return c.source === 'local' ? '#/playlist/' + c.id : '#/remote/' + encodeURIComponent(c.id);
      case 'mix': case 'radio': return '#/mix/' + encodeURIComponent(c.id);
      case 'category':
        if (c.id === 'FEmusic_new_releases') return '#/new';
        if (c.id === 'FEmusic_charts') return '#/charts';
        if (c.id === 'FEmusic_moods_and_genres') return '#/search';
        return c.params ? '#/mood?params=' + encodeURIComponent(c.params) + '&title=' + encodeURIComponent(c.title) : c.id ? '#/browse/' + encodeURIComponent(c.id) : null;
      default: return null;
    }
  };

  /** Plays a card directly (fab button). */
  R.playCard = async (c) => {
    try {
      if (c.track) return R.player.playTracks([c.track], 0, { type: 'track', title: c.title });
      let tracks = [], title = c.title, ctx = { type: c.type, id: c.id, title };
      switch (c.type) {
        case 'album': case 'single': tracks = (await R.api('Album/' + encodeURIComponent(c.id))).tracks; break;
        case 'playlist': tracks = (await R.api(c.source === 'local' ? 'Playlists/' + c.id : 'Remote/Playlist/' + encodeURIComponent(c.id))).tracks; break;
        case 'mix': case 'radio': tracks = (await R.api('Mix/' + encodeURIComponent(c.id))).tracks; break;
        case 'artist': return R.startRadio({ type: 'artist', id: c.source === 'youtube' ? c.id : null, name: c.title });
        default: return R.go(R.cardHref(c));
      }
      if (!tracks.length) return R.toast('Nothing to play');
      R.player.playTracks(tracks, 0, ctx);
    } catch (e) { R.fail(e); }
  };

  R.cardEl = (c) => {
    if (c.type === 'category') {
      const el = R.h(`<a class="card category" style="--c:${esc(c.color || R.hashColor(c.title))}" href="${esc(R.cardHref(c))}"><div class="t">${esc(c.title)}</div></a>`);
      return el;
    }
    const isGen = c.source === 'generated';
    const art = isGen
      ? `<div class="gen ${c.thumbnail ? 'with-img' : ''}" style="--c:${esc(c.color || R.hashColor(c.id))}">${c.thumbnail ? `<img loading="lazy" src="${esc(R.img(c.thumbnail))}" alt="" style="position:absolute;inset:0;width:100%;height:100%;object-fit:cover;opacity:.55;z-index:-1">` : ''}<span>${esc(c.title)}</span></div>`
      : c.thumbnail ? `<img loading="lazy" src="${esc(R.img(c.thumbnail))}" alt="">` : `<div class="ph" style="width:100%;height:100%;background:${R.hashColor(c.title)}">${R.icon(c.type === 'artist' ? 'artist' : c.type === 'album' ? 'album' : 'music')}</div>`;
    const el = R.h(`<div class="card ${c.type === 'artist' ? 'artist' : ''}"><div class="art" style="isolation:isolate">${art}</div><div class="t" title="${esc(c.title)}">${esc(c.title)}</div><div class="s">${esc(c.subtitle || '')}</div><button class="fab" title="Play">${R.icon('play')}</button></div>`);
    el.addEventListener('click', (e) => {
      if (e.target.closest('.fab')) { e.stopPropagation(); return R.playCard(c); }
      if (c.track && !R.cardHref(c)) return R.player.playTracks([c.track], 0, { type: 'track', title: c.title });
      const href = R.cardHref(c);
      if (href) R.go(href);
      else if (c.track) R.player.playTracks([c.track], 0);
    });
    el.addEventListener('contextmenu', (e) => {
      e.preventDefault();
      if (c.track) R.trackMenu(e, c.track);
      else R.cardMenu(e, c);
    });
    return el;
  };

  R.cardMenu = (e, c) => {
    const items = [{ label: 'Play', icon: 'play', action: () => R.playCard(c) }];
    if (c.type === 'artist') items.push({ label: 'Start artist radio', icon: 'radio', action: () => R.startRadio({ type: 'artist', id: c.source === 'youtube' ? c.id : null, name: c.title }) });
    if (c.type === 'album' || c.type === 'single' || (c.type === 'playlist' && c.source !== 'local')) {
      items.push({ label: 'Start radio', icon: 'radio', action: () => R.startRadio({ type: c.type === 'playlist' ? 'playlist' : 'album', id: c.id, name: c.title }) });
      items.push({ label: 'Save as playlist', icon: 'playlistAdd', action: async () => { const p = await R.api('Playlists', { body: { name: c.title, fromRemote: c.id } }); R.toast('Created ' + p.title, 'ok'); R.refreshPlaylists(); } });
    }
    if (c.type === 'mix') items.push({ label: 'Save as playlist', icon: 'playlistAdd', action: async () => { const p = await R.api('Playlists', { body: { name: c.title, fromMix: c.id } }); R.toast('Created ' + p.title, 'ok'); R.refreshPlaylists(); } });
    if ((c.type === 'album' || c.type === 'single') && c.source !== 'local') items.push({ label: 'Save to library', icon: 'save', action: async () => { await R.api('Library/Albums/' + encodeURIComponent(c.id), { method: 'POST' }); R.toast('Saved to your library', 'ok'); } });
    if ((c.type === 'album' || c.type === 'single' || c.type === 'playlist') && c.source !== 'local' && R.state.me?.canDownload) items.push({ label: 'Download', icon: 'download', action: async () => { const r = await R.api('Downloads/Remote/' + encodeURIComponent(c.id), { method: 'POST' }); R.toast(`Queued ${R.plural(r.length, 'download')}`, 'ok'); } });
    R.menu(e, items);
  };

  R.shelfEl = (s, { grid = false } = {}) => {
    const wrap = document.createElement('section');
    if (s.title) {
      const more = s.moreId ? `<a class="more" href="#/browse/${encodeURIComponent(s.moreId)}${s.moreParams ? '?params=' + encodeURIComponent(s.moreParams) : ''}">Show all</a>` : '';
      wrap.appendChild(R.h(`<h2 class="section">${esc(s.title)}${more}</h2>`));
      if (s.subtitle) wrap.appendChild(R.h(`<div class="section-sub">${esc(s.subtitle)}</div>`));
    }
    const items = s.items || [];
    if (s.layout === 'list' || (items.length && items.every((c) => c.track && (c.type === 'song' || c.type === 'video')) && s.layout !== 'cards')) {
      const tracks = items.map((c) => c.track).filter(Boolean);
      wrap.appendChild(R.trackList(tracks.slice(0, grid ? 1000 : 10), { context: { type: 'shelf', title: s.title }, album: true, numbers: false }));
      return wrap;
    }
    if (s.layout === 'quick') {
      const g = document.createElement('div');
      g.className = 'quick-grid';
      for (const c of items) {
        const q = R.h(`<div class="quick">${c.thumbnail ? `<img loading="lazy" src="${esc(R.img(c.thumbnail))}" alt="">` : `<div class="ph" style="background:${esc(c.color || R.hashColor(c.title))}">${R.icon(c.id === 'liked' ? 'heartFill' : 'music')}</div>`}<div class="t">${esc(c.title)}</div><button class="fab">${R.icon('play')}</button></div>`);
        q.onclick = (e) => {
          if (e.target.closest('.fab')) return R.playCard(c);
          const href = R.cardHref(c);
          if (href) R.go(href); else R.playCard(c);
        };
        q.oncontextmenu = (e) => { e.preventDefault(); c.track ? R.trackMenu(e, c.track) : R.cardMenu(e, c); };
        g.appendChild(q);
      }
      wrap.appendChild(g);
      return wrap;
    }
    const row = document.createElement('div');
    row.className = grid || items.every((c) => c.type === 'category') ? 'grid' : 'shelf';
    items.forEach((c) => row.appendChild(R.cardEl(c)));
    wrap.appendChild(row);
    if (row.className === 'shelf') {
      let head = wrap.querySelector('h2.section');
      if (!head) { head = R.h('<h2 class="section shelf-untitled"></h2>'); wrap.prepend(head); }
      addScrollButtons(head, row);
    }
    return wrap;
  };

  /** Previous/next buttons for a horizontally scrolling row, shown only while it overflows. */
  function addScrollButtons(head, row) {
    const btns = R.h(`<span class="shelf-btns"><button class="icon-btn round" title="Scroll left" aria-label="Scroll left">${R.icon('left')}</button><button class="icon-btn round" title="Scroll right" aria-label="Scroll right">${R.icon('right')}</button></span>`);
    const [prev, next] = btns.children;
    head.appendChild(btns);
    const step = () => Math.max(200, row.clientWidth * 0.85);
    prev.onclick = () => row.scrollBy({ left: -step(), behavior: 'smooth' });
    next.onclick = () => row.scrollBy({ left: step(), behavior: 'smooth' });
    const update = () => {
      const max = row.scrollWidth - row.clientWidth;
      btns.classList.toggle('hidden', max <= 2);
      prev.disabled = row.scrollLeft <= 2;
      next.disabled = row.scrollLeft >= max - 2;
    };
    row.addEventListener('scroll', update, { passive: true });
    if ('ResizeObserver' in window) new ResizeObserver(update).observe(row);
    requestAnimationFrame(update);
  }

  // ------------------------------------------------------------------ track list
  /**
   * opts: { context, album (show album column), numbers, playlist (editable playlist info), onRemove,
   *         header (bool), thumbs (bool), extraMenu(track) }
   */
  R.trackList = (tracks, opts = {}) => {
    const wrap = document.createElement('div');
    wrap.className = 'tracks' + (opts.album === false ? ' no-album' : '');
    wrap._tracks = tracks;
    if (!tracks.length) {
      wrap.innerHTML = `<div class="list-empty">${esc(opts.empty || 'No songs here yet.')}</div>`;
      return wrap;
    }
    if (opts.header !== false && tracks.length > 3) {
      wrap.appendChild(R.h(`<div class="tr head"><div class="num">#</div><div>Title</div><div class="album">Album</div><div class="end">${R.icon('time', 'small')}</div></div>`));
    }
    const editable = !!opts.playlist?.canEdit;
    tracks.forEach((t, i) => {
      const thumb = opts.thumbs === false ? '' : `<img loading="lazy" src="${esc(R.img(t.thumbnail))}" alt="">`;
      const badge = t.explicit ? '<span class="tag">E</span>' : '';
      const src = t.source === 'local' ? '' : t.downloaded ? `<span title="Available offline in your library">${R.icon('downloaded', 'small')}</span>` : '';
      const artists = (t.artists || []).map((a) => {
        const href = a.itemId ? '#/artist/' + R.normId(a.itemId) : a.id ? '#/artist/' + encodeURIComponent(a.id) : '#/artist/name:' + encodeURIComponent(a.name);
        return `<a href="${href}">${esc(a.name)}</a>`;
      }).join(', ');
      const al = t.album;
      const albumHref = al ? (al.itemId ? '#/album/' + R.normId(al.itemId) : al.id ? '#/album/' + encodeURIComponent(al.id) : null) : null;
      const album = al ? (albumHref ? `<a href="${albumHref}">${esc(al.name)}</a>` : esc(al.name)) : '';
      const row = R.h(`<div class="tr" data-i="${i}" ${editable ? 'draggable="true"' : ''}>
        <div class="num"><span class="n">${opts.numbers === false ? '' : (t.trackNumber && opts.useTrackNumbers ? t.trackNumber : i + 1)}</span><span class="play-ico">${R.icon('play', 'small')}</span></div>
        <div class="title">${thumb}<div><div class="title-text">${esc(t.title)}</div><div class="artists">${badge}${src}<span>${artists || '&nbsp;'}</span></div></div></div>
        <div class="album">${album}</div>
        <div class="end"><button class="icon-btn like ${t.liked ? 'liked' : ''}" title="${t.liked ? 'Remove from Liked Songs' : 'Save to Liked Songs'}">${R.icon(t.liked ? 'heartFill' : 'heart', 'small')}</button><span class="dur">${R.fmt(t.duration)}</span><button class="icon-btn more" title="More">${R.icon('more', 'small')}</button></div>
      </div>`);
      row._track = t;
      wrap.appendChild(row);
    });

    const play = (i) => R.player.playTracks(tracks, i, opts.context);
    wrap.addEventListener('click', (e) => {
      const row = e.target.closest('.tr:not(.head)');
      if (!row || e.target.closest('a')) return;
      const i = +row.dataset.i;
      const t = tracks[i];
      if (e.target.closest('.like')) return R.toggleLike(t, e.target.closest('.like'));
      if (e.target.closest('.more')) return R.trackMenu(e.target.closest('.more'), t, { ...opts, index: i });
      if (e.target.closest('.num') || matchMedia('(max-width: 800px)').matches) return play(i);
      $$('.tr.sel', wrap).forEach((r) => r.classList.remove('sel'));
      row.classList.add('sel');
    });
    wrap.addEventListener('dblclick', (e) => {
      const row = e.target.closest('.tr:not(.head)');
      if (row && !e.target.closest('button,a')) play(+row.dataset.i);
    });
    wrap.addEventListener('contextmenu', (e) => {
      const row = e.target.closest('.tr:not(.head)');
      if (!row) return;
      e.preventDefault();
      R.trackMenu(e, tracks[+row.dataset.i], { ...opts, index: +row.dataset.i });
    });

    if (editable) {
      let dragFrom = null;
      wrap.addEventListener('dragstart', (e) => {
        const row = e.target.closest('.tr');
        dragFrom = +row.dataset.i;
        e.dataTransfer.effectAllowed = 'move';
      });
      wrap.addEventListener('dragover', (e) => {
        const row = e.target.closest('.tr:not(.head)');
        if (dragFrom == null || !row) return;
        e.preventDefault();
        $$('.drag-over', wrap).forEach((r) => r.classList.remove('drag-over'));
        row.classList.add('drag-over');
      });
      wrap.addEventListener('drop', async (e) => {
        e.preventDefault();
        const row = e.target.closest('.tr:not(.head)');
        $$('.drag-over', wrap).forEach((r) => r.classList.remove('drag-over'));
        if (dragFrom == null || !row) return;
        const to = +row.dataset.i;
        const from = dragFrom;
        dragFrom = null;
        if (to === from) return;
        try {
          await R.api(`Playlists/${opts.playlist.id}/Move`, { body: { itemId: tracks[from].itemId, index: to } });
          R.render();
        } catch (err) { R.fail(err); }
      });
      wrap.addEventListener('dragend', () => { dragFrom = null; });
    }
    return wrap;
  };

  // ------------------------------------------------------------------ track actions
  R.toggleLike = async (t, btn) => {
    const liked = !t.liked;
    try {
      const r = await R.api('Library/Like', { body: { track: t, liked } });
      t.liked = liked;
      if (r?.itemId && t.source !== 'local') t.saved = t.saved || liked;
      if (btn) {
        btn.classList.toggle('liked', liked);
        R.setIcon(btn, liked ? 'heartFill' : 'heart');
      }
      R.player.syncLike(t);
      R.toast(liked ? 'Added to Liked Songs' : 'Removed from Liked Songs');
    } catch (e) { R.fail(e); }
  };

  R.addToPlaylist = async (anchor, tracks) => {
    if (!R.state.playlists.length) await R.refreshPlaylists();
    const pls = R.editablePlaylists();
    const items = [
      { search: 'Find a playlist', onInput: (q) => $$('#menu button').forEach((b) => b.classList.toggle('hidden', !!q && b.dataset.label !== '+ new playlist' && !b.dataset.label.includes(q.toLowerCase()))) },
      { label: '+ New playlist', icon: 'plus', action: async () => {
        const name = await R.prompt('New playlist', { value: tracks.length === 1 ? tracks[0].title : 'My playlist', label: 'Name' });
        if (!name) return;
        const p = await R.api('Playlists', { body: { name, tracks } });
        R.toast('Created ' + p.title, 'ok');
        R.refreshPlaylists();
      } },
      '-',
      ...pls.map((p) => ({ label: p.title, icon: 'music', action: async () => {
        const r = await R.api(`Playlists/${p.id}/Tracks`, { body: { tracks } });
        R.toast(r.added ? `Added to ${p.title}` : `Already in ${p.title}`, r.added ? 'ok' : '');
        R.refreshPlaylists();
      } })),
    ];
    R.menu(anchor, items);
  };

  R.startRadio = async (seed) => {
    try {
      R.toast('Starting radio…');
      const st = await R.api('Radio', { body: seed });
      if (!st.tracks?.length) return R.toast('Could not find anything for this station', 'err');
      R.player.playTracks(st.tracks, 0, { type: 'radio', id: st.id, title: st.title }, { radio: st.id });
    } catch (e) { R.fail(e); }
  };

  R.download = async (tracks) => {
    const yt = tracks.filter((t) => t.videoId && t.source !== 'local');
    if (!yt.length) return R.toast('These songs are already in your library');
    const r = await R.api('Downloads', { body: { tracks: yt } });
    const queued = r.filter((d) => d.status === 'queued').length;
    R.toast(queued ? `Downloading ${R.plural(queued, 'song')} to the library` : 'Already downloaded', 'ok');
  };

  R.trackMenu = (anchor, t, opts = {}) => {
    const yt = t.source !== 'local' && t.videoId;
    const firstArtist = t.artists?.[0];
    const artistHref = firstArtist ? (firstArtist.itemId ? '#/artist/' + R.normId(firstArtist.itemId) : firstArtist.id ? '#/artist/' + encodeURIComponent(firstArtist.id) : '#/artist/name:' + encodeURIComponent(firstArtist.name)) : null;
    const al = t.album;
    const albumHref = al ? (al.itemId ? '#/album/' + R.normId(al.itemId) : al.id ? '#/album/' + encodeURIComponent(al.id) : null) : null;
    const head = R.isMobile() ? [{ html: `<img class="cover" src="${esc(R.img(t.thumbnail))}" alt=""><div class="grow" style="min-width:0"><div class="t">${esc(t.title)}</div><div class="s">${esc(R.artistNames(t))}</div></div>` }, '-'] : [];
    const items = [
      ...head,
      { label: 'Add to playlist', icon: 'playlistAdd', action: (e) => R.addToPlaylist(anchor instanceof Event ? e : anchor, [t]), keepOpen: true },
      opts.playlist?.canEdit && t.itemId ? { label: 'Remove from this playlist', icon: 'trash', action: async () => {
        await R.api(`Playlists/${opts.playlist.id}/Remove`, { body: { itemIds: [t.itemId] } });
        R.toast('Removed from playlist');
        R.refreshPlaylists();
        R.render();
      } } : null,
      { label: t.liked ? 'Remove from Liked Songs' : 'Save to Liked Songs', icon: t.liked ? 'heartFill' : 'heart', action: () => R.toggleLike(t) },
      yt ? (t.saved
        ? { label: 'Remove from library', icon: 'saved', action: async () => { await R.api('Library/Tracks/' + t.videoId, { method: 'DELETE' }); t.saved = false; R.toast('Removed from your library'); } }
        : { label: 'Save to library', icon: 'save', action: async () => { await R.api('Library/Tracks', { body: { tracks: [t] } }); t.saved = true; R.toast('Saved to your library', 'ok'); } }) : null,
      '-',
      { label: 'Play next', icon: 'queueNext', action: () => { R.player.playNext([t]); R.toast('Playing next'); } },
      { label: 'Add to queue', icon: 'queue', action: () => { R.player.addToQueue([t]); R.toast('Added to queue'); } },
      { label: 'Go to song radio', icon: 'radio', action: () => R.startRadio({ type: 'track', id: t.videoId, track: t, name: t.title }) },
      '-',
      artistHref ? { label: 'Go to artist', icon: 'artist', action: () => R.go(artistHref) } : null,
      albumHref ? { label: 'Go to album', icon: 'album', action: () => R.go(albumHref) } : null,
      yt && R.state.me?.canDownload && !t.downloaded ? { label: 'Download to library', icon: 'download', action: () => R.download([t]) } : null,
      yt && R.state.me?.canDownload && t.downloaded ? { label: 'Download again', icon: 'download', action: async () => { await R.api('Downloads', { body: { tracks: [t], force: true } }); R.toast('Queued', 'ok'); } } : null,
      { label: 'Not interested', icon: 'ban', action: async () => { await R.api('Library/Dislike', { body: { key: t.key || ('yt:' + t.videoId), disliked: true } }); R.toast("We won't recommend this song"); } },
      yt ? { label: 'Copy YouTube Music link', icon: 'link', action: async () => { await navigator.clipboard.writeText('https://music.youtube.com/watch?v=' + t.videoId); R.toast('Link copied'); } } : null,
      ...(opts.extraMenu ? opts.extraMenu(t) : []),
    ];
    R.menu(anchor, items);
  };

  R.playlistMenu = (anchor, p) => {
    R.menu(anchor, [
      { label: 'Play', icon: 'play', action: async () => { const full = await R.api('Playlists/' + p.id); R.player.playTracks(full.tracks, 0, { type: 'playlist', id: p.id, title: p.title }); } },
      { label: 'Start radio', icon: 'radio', action: () => R.startRadio({ type: 'playlist', id: p.id, name: p.title }) },
      { label: 'Duplicate', icon: 'copy', action: async () => { const r = await R.api(`Playlists/${p.id}/Duplicate`, { body: {} }); await R.refreshPlaylists(); R.go('#/playlist/' + r.id); } },
      p.canEdit && p.ownerId && R.normId(p.ownerId) === R.normId(R.auth.userId) ? { label: 'Delete', icon: 'trash', action: async () => {
        if (!(await R.confirm('Delete from Your Library?', `This will delete "${p.title}" for everyone it's shared with.`))) return;
        await R.api('Playlists/' + p.id, { method: 'DELETE' });
        R.toast('Playlist deleted');
        await R.refreshPlaylists();
        if (location.hash === '#/playlist/' + p.id) R.go('#/library');
      } } : null,
    ]);
  };

  // ------------------------------------------------------------------ player
  const audio = $('#audio');
  const P = (R.player = {
    queue: [],
    index: -1,
    orig: null,
    shuffle: false,
    repeat: 'off',
    radio: null,
    context: null,
    listened: 0,
    lastTime: 0,
    loadingRadio: false,
    retried: false,
    loadToken: 0,
    failedToken: -1,
    fails: 0,
    started: false, // whether a song has been started this session: the now-playing bar stays hidden until then
  });
  const syncTrackShown = () => document.body.classList.toggle('no-track', !P.queue[P.index] || !P.started);

  function playbackFailed(t, why) {
    if (P.failedToken === P.loadToken) return;
    P.failedToken = P.loadToken;
    P.fails++;
    console.warn('Playback failed', t?.title, why);
    if (P.fails >= 3) {
      audio.pause();
      R.toast('Playback keeps failing. If streaming songs won\'t play, ask an admin to check yt-dlp in the wave.form settings.', 'err');
      P.fails = 0;
      return;
    }
    R.toast(`Can't play "${t?.title}" — skipping`, 'err');
    setTimeout(() => P.next(false), 800);
  }

  const cur = () => P.queue[P.index];
  function queueChanged() {
    if (R.rightTab === 'queue') R.renderRight();
    R.immersive?.queueChanged();
  }
  P.current = cur;

  function save() {
    try {
      localStorage.setItem('resonance_player', JSON.stringify({
        queue: P.queue.slice(Math.max(0, P.index - 50), P.index + 300),
        index: Math.min(P.index, 50),
        shuffle: P.shuffle, repeat: P.repeat, radio: P.radio, context: P.context,
        position: audio.currentTime || 0, volume: audio.volume, muted: audio.muted,
      }));
    } catch { /* quota */ }
  }
  P.save = save;

  async function restore() {
    let s;
    try { s = JSON.parse(localStorage.getItem('resonance_player') || 'null'); } catch { s = null; }
    audio.volume = s?.volume ?? 0.8;
    audio.muted = !!s?.muted;
    updateVolume();
    if (!s?.queue?.length) return;
    P.queue = s.queue; P.index = Math.max(0, Math.min(s.index, s.queue.length - 1));
    P.shuffle = !!s.shuffle; P.repeat = s.repeat || 'off'; P.radio = s.radio || null; P.context = s.context;
    updateButtons();
    showNowPlaying();
    P.pendingSeek = s.position || 0;
  }
  P.restore = restore;

  async function ensureUrl(t, force = false) {
    if (t.streamUrl && !force && Date.now() - (t._urlAt || 0) < 6 * 3600e3) return t.streamUrl;
    const [a] = await R.api('Annotate', { body: { tracks: [t] } });
    Object.assign(t, { streamUrl: a.streamUrl, liked: a.liked, saved: a.saved, downloaded: a.downloaded, _urlAt: Date.now() });
    if (!t.streamUrl) throw new Error(t.source === 'local' ? 'its file isn\'t on the server any more' : 'it isn\'t available');
    return t.streamUrl;
  }

  async function load(autoplay = true, seek = 0) {
    const t = cur();
    if (!t) return;
    P.listened = 0; P.lastTime = 0; P.retried = false; P.ended = false; P.npKey = null;
    if (autoplay) P.started = true;
    const token = ++P.loadToken;
    showNowPlaying();
    try {
      const u = await ensureUrl(t);
      if (cur() !== t || token !== P.loadToken) return;
      audio.src = R.mediaUrl(u);
      if (seek) audio.currentTime = seek;
      // failures surface through the audio 'error' event
      if (autoplay) await audio.play().catch(() => {});
    } catch (e) {
      if (token === P.loadToken) playbackFailed(t, e.message);
    }
    prefetchNext();
    maybeExtendRadio();
    save();
    if (R.rightTab) R.renderRight();
  }

  function prefetchNext() {
    const n = P.queue[P.index + 1];
    if (n?.videoId && n.source !== 'local' && !n.downloaded) R.api(`Stream/${n.videoId}/Prefetch`, { method: 'POST' }).catch(() => {});
  }

  async function maybeExtendRadio() {
    if (!P.radio || P.loadingRadio || P.queue.length - P.index > 4) return;
    P.loadingRadio = true;
    try {
      const recent = P.queue.slice(Math.max(0, P.index - 5), P.index + 1);
      const more = await R.api(`Radio/${P.radio}/Next`, { body: { recent } });
      const have = new Set(P.queue.map((x) => x.key));
      P.queue.push(...more.filter((x) => !have.has(x.key)));
      queueChanged();
    } catch (e) {
      if (e.status === 404 || e.status === 400) {
        // station expired: restart from the current track
        const t = cur();
        if (t) {
          try {
            const st = await R.api('Radio', { body: { type: 'track', id: t.videoId, track: t } });
            P.radio = st.id;
            P.queue.push(...st.tracks.filter((x) => !R.sameTrack(x, t)));
          } catch { P.radio = null; }
        }
      }
    } finally { P.loadingRadio = false; updateButtons(); }
  }

  function report(t, ended) {
    if (!t || P.listened < 3) return;
    const seconds = Math.round(P.listened);
    const skipped = !ended && seconds < Math.min(30, (t.duration || 60) * 0.5);
    R.api('Played', { keepalive: true, body: { track: t, seconds, skipped, client: R.client, context: P.context ? `${P.context.type}:${P.context.id || P.context.title || ''}` : null } }).catch(() => {});
    P.listened = 0;
  }

  P.playTracks = (tracks, start = 0, context = null, { radio = null } = {}) => {
    if (!tracks?.length) return;
    report(cur(), false);
    const now = Date.now();
    const list = tracks.map((t) => ({ ...t, _urlAt: t._urlAt || now }));
    P.context = context;
    P.radio = radio;
    if (P.shuffle) {
      const first = list.splice(start, 1)[0];
      P.orig = [first, ...list];
      P.queue = [first, ...shuffled(list)];
      P.index = 0;
    } else {
      P.orig = null;
      P.queue = list;
      P.index = start;
    }
    updateButtons();
    load(true);
  };

  P.playAt = (i) => {
    if (i < 0 || i >= P.queue.length) return;
    report(cur(), false);
    P.index = i;
    load(true);
  };

  P.next = (auto = false) => {
    const t = cur();
    report(t, auto);
    if (auto && P.repeat === 'one') { audio.currentTime = 0; audio.play(); return; }
    if (P.index < P.queue.length - 1) { P.index++; load(true); return; }
    if (P.repeat === 'all' && P.queue.length) { P.index = 0; load(true); return; }
    // end of queue: autoplay similar music
    if (t) {
      R.toast('Autoplaying similar music');
      R.api('Radio', { body: { type: 'track', id: t.videoId, track: t, name: t.title } }).then((st) => {
        P.radio = st.id;
        const fresh = st.tracks.filter((x) => !R.sameTrack(x, t));
        if (!fresh.length) return;
        P.queue.push(...fresh);
        P.index++;
        updateButtons();
        load(true);
      }).catch(R.fail);
    }
  };

  P.prev = () => {
    if (audio.currentTime > 3 || P.index <= 0) { audio.currentTime = 0; return; }
    report(cur(), false);
    P.index--;
    load(true);
  };

  P.toggle = () => {
    if (!cur()) return;
    if (!audio.src) return load(true, P.pendingSeek || 0).then(() => { P.pendingSeek = 0; });
    if (audio.paused) audio.play().catch(R.fail); else audio.pause();
  };

  P.stop = () => { if (P.npKey) { P.npKey = null; R.api('Scrobbles/NowPlaying', { method: 'DELETE' }).catch(() => {}); } audio.pause(); audio.removeAttribute('src'); P.started = false; syncTrackShown(); P.native(); R.closeFull?.(); R.immersive?.close(); };

  P.playNext = (tracks) => {
    if (!cur()) return P.playTracks(tracks, 0);
    P.queue.splice(P.index + 1, 0, ...tracks.map((t) => ({ ...t, _user: true, _urlAt: t._urlAt || Date.now() })));
    save();
    queueChanged();
  };

  P.addToQueue = (tracks) => {
    if (!cur()) return P.playTracks(tracks, 0);
    let pos = P.index + 1;
    while (pos < P.queue.length && P.queue[pos]._user) pos++;
    P.queue.splice(pos, 0, ...tracks.map((t) => ({ ...t, _user: true, _urlAt: t._urlAt || Date.now() })));
    save();
    queueChanged();
  };

  P.removeAt = (i) => {
    if (i === P.index) return;
    P.queue.splice(i, 1);
    if (i < P.index) P.index--;
    save();
    queueChanged();
  };

  P.clearUpcoming = () => {
    P.queue.splice(P.index + 1);
    P.radio = null;
    updateButtons();
    save();
    queueChanged();
  };

  function shuffled(arr) {
    const a = arr.slice();
    for (let i = a.length - 1; i > 0; i--) {
      const j = Math.floor(Math.random() * (i + 1));
      [a[i], a[j]] = [a[j], a[i]];
    }
    return a;
  }

  P.toggleShuffle = () => {
    P.shuffle = !P.shuffle;
    const c = cur();
    if (P.shuffle) {
      P.orig = P.queue.slice();
      const upcoming = P.queue.slice(P.index + 1);
      P.queue = [...P.queue.slice(0, P.index + 1), ...shuffled(upcoming)];
    } else if (P.orig) {
      const idx = P.orig.indexOf(c);
      P.queue = P.orig;
      P.index = Math.max(0, idx);
      P.orig = null;
    }
    updateButtons();
    save();
    queueChanged();
  };

  P.cycleRepeat = () => {
    P.repeat = P.repeat === 'off' ? 'all' : P.repeat === 'all' ? 'one' : 'off';
    updateButtons();
    save();
  };

  function updateButtons() {
    for (const id of ['#btn-shuffle', '#fp-shuffle', '#imm-shuffle']) $(id).classList.toggle('on', P.shuffle);
    for (const id of ['#btn-repeat', '#fp-repeat', '#imm-repeat']) {
      const rb = $(id);
      rb.classList.toggle('on', P.repeat !== 'off');
      R.setIcon(rb, P.repeat === 'one' ? 'repeatOne' : 'repeat');
    }
    $('#radio-badge').classList.toggle('hidden', !P.radio);
  }

  function showNowPlaying() {
    const t = cur();
    $('#np-art').src = artFor(t);
    $('#np-title').textContent = t?.title || '';
    $('#np-artist').innerHTML = t ? (t.artists || []).map((a) => {
      const href = a.itemId ? '#/artist/' + R.normId(a.itemId) : a.id ? '#/artist/' + encodeURIComponent(a.id) : '#/artist/name:' + encodeURIComponent(a.name);
      return `<a href="${href}">${esc(a.name)}</a>`;
    }).join(', ') : '';
    P.syncLike(t);
    document.title = t ? `${t.title} • ${R.artistNames(t)}` : 'wave.form';
    syncTrackShown();
    $('#fp-art').src = artFor(t);
    $('#fp-title').textContent = t?.title || '';
    $('#fp-artist').textContent = t ? R.artistNames(t) : '';
    $('#fp-ctx').textContent = P.context?.title || (P.radio ? 'Radio' : 'Your queue');
    R.theme.follow(t);
    R.immersive?.update(t);
    P.markPlaying();
    if ('mediaSession' in navigator && t) {
      navigator.mediaSession.metadata = new MediaMetadata({
        title: t.title,
        artist: R.artistNames(t),
        album: t.album?.name || '',
        artwork: t.thumbnail ? [{ src: R.img(t.thumbnail), sizes: '544x544' }] : [],
      });
    }
  }

  P.syncLike = (t) => {
    const c = cur();
    if (!c) return;
    if (t && t !== c && R.sameTrack(t, c)) c.liked = t.liked;
    for (const btn of [$('#np-like'), $('#fp-like'), $('#imm-like')]) {
      btn.classList.toggle('liked', !!c.liked);
      R.setIcon(btn, c.liked ? 'heartFill' : 'heart');
    }
  };

  P.markPlaying = () => {
    const c = cur();
    $$('.tr.playing').forEach((r) => r.classList.remove('playing'));
    if (!c) return;
    $$('.tracks').forEach((list) => {
      $$('.tr:not(.head)', list).forEach((row) => { if (R.sameTrack(row._track, c)) row.classList.add('playing'); });
    });
  };

  function updateVolume() {
    const v = $('#volume');
    v.value = Math.round(audio.volume * 100);
    v.style.setProperty('--p', (audio.muted ? 0 : v.value) + '%');
    const iv = $('#imm-volume');
    iv.value = v.value;
    iv.style.setProperty('--p', (audio.muted ? 0 : v.value) + '%');
    R.setIcon($('#btn-mute'), audio.muted || audio.volume === 0 ? 'volumeOff' : 'volume');
  }

  // ------------------------------------------------------------------ wavy progress (M3 Expressive)
  // The played part of the seek bar is a sine wave that travels while music plays and flattens when paused.
  const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)');
  const waves = [];
  function makeWave(wrap) {
    const svg = wrap.querySelector('svg');
    const input = wrap.querySelector('input');
    const NS = 'http://www.w3.org/2000/svg';
    const rest = document.createElementNS(NS, 'path'), played = document.createElementNS(NS, 'path'), knob = document.createElementNS(NS, 'rect');
    rest.setAttribute('class', 'rest'); played.setAttribute('class', 'played'); knob.setAttribute('class', 'knob');
    knob.setAttribute('rx', '2');
    svg.append(rest, played, knob);
    const big = wrap.classList.contains('big');
    const w = { amp: 0, phase: 0, src: null, s: [0, 0, 0] };
    // wave.form draws the seek bar as a waveform: bars, accent up to the playhead, that breathe while music plays.
    // Their heights are a fixed pattern shifted per song, so each song keeps its own shape.
    const drawBars = (dt) => {
      wrap.classList.add('bars');
      const width = wrap.clientWidth, h = wrap.clientHeight;
      if (!width) return false;
      const target = audio.paused || input.matches(':active') ? 0 : 1;
      w.amp += (target - w.amp) * Math.min(1, dt / 220);
      if (Math.abs(target - w.amp) < 0.01) w.amp = target;
      if (!reduceMotion.matches) w.phase = (w.phase + dt * 0.005) % (Math.PI * 2);
      if (w.src !== audio.currentSrc) {
        w.src = audio.currentSrc;
        let hh = 0;
        for (const c of String(w.src)) hh = (hh * 31 + c.charCodeAt(0)) | 0;
        hh = Math.abs(hh);
        w.s = [(hh % 997) / 50, ((hh >> 10) % 991) / 50, ((hh >> 20) % 983) / 50];
      }
      const step = big ? 6 : 5, n = Math.max(1, Math.floor((width - 3) / step) + 1);
      const x = (input.value / input.max) * width, cy = h / 2;
      let dp = '', dr = '';
      for (let i = 0; i < n; i++) {
        const bx = 1.5 + i * step;
        const v = Math.min(1, Math.abs(Math.sin(i * 0.55 + w.s[0]) * 0.6 + Math.sin(i * 1.7 + w.s[1]) * 0.3 + Math.sin(i * 0.13 + w.s[2]) * 0.25));
        const live = reduceMotion.matches ? 0 : w.amp * 0.16 * Math.sin(w.phase * 2 + i * 0.9);
        const bh = Math.max(3, Math.min(h, h * ((0.16 + v * 0.84) * (0.82 + 0.18 * w.amp) + live)));
        const seg = `M${bx.toFixed(1)} ${(cy - bh / 2 + 1.5).toFixed(1)}V${(cy + bh / 2 - 1.5).toFixed(1)}`;
        if (bx <= x) dp += seg; else dr += seg;
      }
      played.setAttribute('d', dp);
      rest.setAttribute('d', dr);
      knob.setAttribute('height', 0);
      return w.amp !== target;
    };
    /** Redraws; `dt` (ms) advances the animation. Returns whether the wave is still settling. */
    w.draw = (dt = 0) => {
      if (document.documentElement.dataset.theme === 'waveform') return drawBars(dt);
      wrap.classList.remove('bars');
      const width = wrap.clientWidth, h = wrap.clientHeight;
      if (!width) return false;
      const target = audio.paused || input.matches(':active') ? 0 : big ? 4 : 3;
      w.amp += (target - w.amp) * Math.min(1, dt / 140);
      if (Math.abs(target - w.amp) < 0.02) w.amp = target;
      if (!reduceMotion.matches) w.phase = (w.phase + dt * 0.0045) % (Math.PI * 2);
      const len = big ? 40 : 32, cy = h / 2, gap = 6, x = (input.value / input.max) * width;
      const end = x - gap;
      if (end > 3) {
        const y = (xi) => (cy + w.amp * Math.sin((xi / len) * Math.PI * 2 - w.phase)).toFixed(2);
        let d = `M3 ${y(3)}`;
        for (let xi = 5; xi <= end; xi += 2) d += `L${xi} ${y(xi)}`;
        played.setAttribute('d', d);
      } else played.setAttribute('d', '');
      rest.setAttribute('d', x + gap < width - 3 ? `M${(x + gap).toFixed(1)} ${cy}L${width - 3} ${cy}` : '');
      const kh = big ? 22 : 16;
      knob.setAttribute('x', (Math.min(width - 4, Math.max(0, x - 2))).toFixed(1));
      knob.setAttribute('y', cy - kh / 2);
      knob.setAttribute('width', 4);
      knob.setAttribute('height', kh);
      return w.amp !== target;
    };
    waves.push(w);
    return w;
  }
  let waveRaf = 0, waveTs = 0;
  function waveTick(ts) {
    const dt = waveTs ? Math.min(64, ts - waveTs) : 16;
    waveTs = ts;
    let settling = false;
    for (const w of waves) if (w.draw(dt)) settling = true;
    if (!audio.paused || settling) waveRaf = requestAnimationFrame(waveTick);
    else { waveRaf = 0; waveTs = 0; }
  }
  function wavesKick() { if (!waveRaf) waveRaf = requestAnimationFrame(waveTick); }
  addEventListener('resize', () => waves.forEach((w) => w.draw()));
  addEventListener('resonance-theme', () => waves.forEach((w) => w.draw()));
  const seekers = [
    { input: $('#seek'), cur: $('#time-cur'), wave: makeWave($('#seek-wavy')) },
    { input: $('#fp-seek'), cur: $('#fp-cur'), wave: makeWave($('#fp-seek-wavy')) },
    { input: $('#imm-seek'), cur: $('#imm-cur') },
  ];

  // The desktop and phone apps show what's playing on Discord, the lock screen and the media notification, and
  // send the controls pressed there back as 'resonance-native' events.
  P.native = () => {
    const native = window.ResonanceNative;
    if (!native?.playerState) return;
    const t = cur();
    if (!t || !P.started) { native.playerState({ active: false }); return; }
    const d = isFinite(audio.duration) && audio.duration > 0 ? audio.duration : (t.duration || 0);
    let artwork = null;
    try { artwork = t.thumbnail ? new URL(R.img(t.thumbnail), location.href).href : null; } catch { /* ignore */ }
    native.playerState({
      active: true,
      playing: !audio.paused,
      title: t.title || '',
      artist: R.artistNames(t),
      album: t.album?.name || null,
      artwork,
      durationMs: Math.round(d * 1000),
      positionMs: Math.round((audio.currentTime || 0) * 1000),
    });
  };
  window.addEventListener('resonance-native', (e) => {
    const { command, position } = e.detail || {};
    if (command === 'play') { if (audio.paused || !audio.src) P.toggle(); }
    else if (command === 'pause') audio.pause();
    else if (command === 'toggle') P.toggle();
    else if (command === 'next') P.next(false);
    else if (command === 'previous') P.prev();
    else if (command === 'seek' && Number.isFinite(position)) audio.currentTime = Math.max(0, position);
  });

  // audio events
  function syncPlaying() {
    const playing = !audio.paused;
    if (playing && !P.started) { P.started = true; syncTrackShown(); }
    document.body.classList.toggle('is-playing', playing);
    for (const id of ['#btn-play', '#fp-play', '#imm-play']) {
      R.setIcon($(id), playing ? 'pause' : 'play');
      $(id).title = playing ? 'Pause' : 'Play';
    }
    if ('mediaSession' in navigator) navigator.mediaSession.playbackState = playing ? 'playing' : 'paused';
    wavesKick();
    P.native();
  }
  audio.addEventListener('play', syncPlaying);
  audio.addEventListener('pause', () => { syncPlaying(); save(); });
  audio.addEventListener('ended', () => { P.ended = true; P.next(true); });
  audio.addEventListener('seeked', () => P.native());
  audio.addEventListener('durationchange', () => P.native());
  audio.addEventListener('timeupdate', () => {
    const t = audio.currentTime;
    if (!audio.paused && t > P.lastTime && t - P.lastTime < 2) P.listened += t - P.lastTime;
    P.lastTime = t;
    const d = audio.duration || cur()?.duration || 0;
    const frac = d ? Math.min(1, t / d) : 0;
    for (const sk of seekers) {
      if (sk.dragging) continue;
      sk.input.value = Math.round(frac * 1000);
      sk.input.style.setProperty('--p', frac * 100 + '%');
      sk.cur.textContent = R.fmt(t);
      sk.wave?.draw();
    }
    $('#time-total').textContent = $('#fp-total').textContent = R.fmt(d);
    $('#imm-left').textContent = '-' + R.fmt(Math.max(0, d - t));
    $('#mini-progress').style.width = frac * 100 + '%';
    if (R.onTime) R.onTime(t);
    if (R.immOnTime) R.immOnTime(t);
    if ('mediaSession' in navigator && d && isFinite(d)) {
      try { navigator.mediaSession.setPositionState({ duration: d, position: Math.min(t, d), playbackRate: 1 }); } catch { /* ignore */ }
    }
  });
  audio.addEventListener('playing', () => {
    P.fails = 0;
    // Tell the scrobbler what's on (shown on the Stats page and to other apps); once per track.
    const t = cur();
    if (t && !P.npKey) {
      P.npKey = t.key || t.videoId || t.itemId || t.title;
      R.api('Scrobbles/NowPlaying', { body: { track: t } }).catch(() => {});
    }
  });
  audio.addEventListener('error', async () => {
    const t = cur();
    if (!t || !audio.getAttribute('src')) return;
    const token = P.loadToken;
    if (!P.retried) {
      // the signed URL may have expired, or YouTube rotated the stream: get a fresh one once
      P.retried = true;
      const pos = audio.currentTime;
      let u;
      try { u = await ensureUrl(t, true); } catch (e) { if (token === P.loadToken) playbackFailed(t, e.message); return; }
      if (token !== P.loadToken) return;
      audio.src = R.mediaUrl(u) + '&r=' + Date.now();
      if (pos) audio.currentTime = pos;
      audio.play().catch(() => {}); // a second failure fires 'error' again
      return;
    }
    if (token === P.loadToken) playbackFailed(t, audio.error?.message);
  });
  setInterval(() => { if (!audio.paused) save(); }, 10000);

  // controls
  $('#btn-play').onclick = () => P.toggle();
  $('#btn-next').onclick = () => P.next(false);
  $('#btn-prev').onclick = () => P.prev();
  $('#btn-shuffle').onclick = () => P.toggleShuffle();
  $('#btn-repeat').onclick = () => P.cycleRepeat();
  $('#np-like').onclick = () => cur() && R.toggleLike(cur(), $('#np-like'));
  $('#np-title').onclick = () => {
    const t = cur();
    if (!t || R.isMobile()) return;
    const al = t.album;
    if (al?.itemId) R.go('#/album/' + R.normId(al.itemId));
    else if (al?.id) R.go('#/album/' + encodeURIComponent(al.id));
  };
  $('#np-art').onclick = () => { if (!R.isMobile()) R.openRight('lyrics'); };

  // ------------------------------------------------------------------ full-screen player (phones)
  const fp = $('#fullplayer');
  let fpOverlay = 0;
  R.openFull = () => {
    if (!cur() || !P.started || fp.classList.contains('open')) return;
    fp.classList.add('open');
    fp.setAttribute('aria-hidden', 'false');
    fpOverlay = R.pushOverlay(() => { fpOverlay = 0; R.closeFull(); });
    requestAnimationFrame(() => waves.forEach((w) => w.draw()));
  };
  R.closeFull = () => {
    if (!fp.classList.contains('open')) return;
    fp.classList.remove('open');
    fp.setAttribute('aria-hidden', 'true');
    if (fpOverlay) { const id = fpOverlay; fpOverlay = 0; R.dropOverlay(id); }
  };
  $('#fp-close').onclick = () => R.closeFull();
  $('#fp-play').onclick = () => P.toggle();
  $('#fp-next').onclick = () => P.next(false);
  $('#fp-prev').onclick = () => P.prev();
  $('#fp-shuffle').onclick = () => P.toggleShuffle();
  $('#fp-repeat').onclick = () => P.cycleRepeat();
  $('#fp-like').onclick = () => cur() && R.toggleLike(cur(), $('#fp-like'));
  $('#fp-more').onclick = (e) => cur() && R.trackMenu(e.currentTarget, cur());
  $('#fp-lyrics').onclick = () => R.openRight('lyrics');
  $('#fp-queue').onclick = () => R.openRight('queue');
  $('#fp-related').onclick = () => R.openRight('related');
  R.dragToDismiss(fp, () => R.closeFull(), (e) => !e.target.closest('.fp-seek, .fp-controls, .fp-actions, button'));
  // swipe the artwork sideways to change song
  swipeToSkip($('.fp-art-wrap'));

  // the mini player: tap opens the full player, swipe sideways skips
  $('#player').addEventListener('click', (e) => {
    if (!R.isMobile() || e.target.closest('button') || $('#player')._swiped) return;
    R.openFull();
  });
  swipeToSkip($('#player .np'), $('#player'));
  function swipeToSkip(el, flagEl = el) {
    let x0 = null, y0 = 0;
    el.addEventListener('touchstart', (e) => { x0 = e.touches[0].clientX; y0 = e.touches[0].clientY; flagEl._swiped = false; }, { passive: true });
    el.addEventListener('touchmove', (e) => {
      if (x0 == null) return;
      const dx = e.touches[0].clientX - x0;
      if (Math.abs(e.touches[0].clientY - y0) > Math.abs(dx)) { x0 = null; el.style.transform = ''; return; }
      el.style.transition = 'none';
      el.style.transform = `translateX(${dx * 0.6}px)`;
      el.style.opacity = String(1 - Math.min(0.6, Math.abs(dx) / 400));
    }, { passive: true });
    el.addEventListener('touchend', (e) => {
      if (x0 == null) return;
      const dx = e.changedTouches[0].clientX - x0;
      x0 = null;
      el.style.transition = '';
      el.style.transform = '';
      el.style.opacity = '';
      if (Math.abs(dx) < 60) return;
      flagEl._swiped = true;
      setTimeout(() => { flagEl._swiped = false; }, 350);
      if (dx < 0) P.next(false); else P.prev();
    });
  }
  for (const sk of seekers) {
    const { input } = sk;
    input.addEventListener('input', () => {
      sk.dragging = true;
      input.style.setProperty('--p', (input.value / 10) + '%');
      const d = audio.duration || cur()?.duration || 0;
      sk.cur.textContent = R.fmt((input.value / 1000) * d);
      sk.wave?.draw();
    });
    input.addEventListener('change', () => {
      const d = audio.duration || cur()?.duration || 0;
      if (d) audio.currentTime = (input.value / 1000) * d;
      sk.dragging = false;
    });
  }
  for (const id of ['#volume', '#imm-volume']) $(id).addEventListener('input', (e) => { audio.volume = e.target.value / 100; audio.muted = false; updateVolume(); });
  $('#btn-mute').onclick = () => { audio.muted = !audio.muted; updateVolume(); save(); };
  $('#btn-queue').onclick = () => R.toggleRight('queue');
  $('#btn-lyrics').onclick = () => R.toggleRight('lyrics');

  if ('mediaSession' in navigator) {
    const ms = navigator.mediaSession;
    ms.setActionHandler('play', () => P.toggle());
    ms.setActionHandler('pause', () => audio.pause());
    ms.setActionHandler('nexttrack', () => P.next(false));
    ms.setActionHandler('previoustrack', () => P.prev());
    try { ms.setActionHandler('seekto', (d) => { audio.currentTime = d.seekTime; }); } catch { /* unsupported */ }
  }

  document.addEventListener('keydown', (e) => {
    if (e.target.closest('input, textarea, select') || e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.code === 'Space') { e.preventDefault(); P.toggle(); }
    else if (e.key === 'ArrowRight' && e.shiftKey) P.next(false);
    else if (e.key === 'ArrowLeft' && e.shiftKey) P.prev();
    else if (e.key === 'ArrowRight') audio.currentTime = Math.min((audio.duration || 0), audio.currentTime + 5);
    else if (e.key === 'ArrowLeft') audio.currentTime = Math.max(0, audio.currentTime - 5);
    else if (e.key === 'l') { if (cur()) R.toggleLike(cur(), $('#np-like')); }
    else if (e.key === 's') P.toggleShuffle();
    else if (e.key === 'r') P.cycleRepeat();
    else if (e.key === '/') { e.preventDefault(); $('#search-input').focus(); }
  });
  window.addEventListener('beforeunload', () => { report(cur(), false); save(); });

  // ------------------------------------------------------------------ immersive player (desktop)
  // A full-window Now Playing in the style of Apple Music: the artwork, blurred and drifting, fills the window, with
  // big artwork and controls on the left and time-synced lyrics (or what's next) on the right.
  R.immersive = (() => {
    const el = $('#immersive');
    const right = $('#imm-right');
    let tab = localStorage.getItem('resonance_imm_tab') || 'lyrics';
    let shownFor = null, token = 0;
    const isOpen = () => document.body.classList.contains('immersive-open');
    const setTab = (name) => {
      tab = name;
      localStorage.setItem('resonance_imm_tab', name);
      $$('.imm-tabs [data-imm]').forEach((b) => b.classList.toggle('active', b.dataset.imm === name));
      el.classList.toggle('art-only', name === 'none');
      shownFor = null;
      renderRight();
    };
    async function renderRight() {
      const t = cur();
      R.immOnTime = null;
      if (!isOpen() || !t) return;
      if (tab === 'none') { right.replaceChildren(); shownFor = null; return; }
      if (tab === 'queue') {
        const box = R.h('<div class="imm-queue"></div>');
        const next = P.queue.slice(P.index + 1, P.index + 41);
        box.appendChild(R.h(`<div class="imm-q-head">${next.length ? `Next from ${esc(P.context?.title || (P.radio ? 'Radio' : 'your queue'))}` : 'Nothing queued after this song'}</div>`));
        next.forEach((x, j) => {
          const row = R.h(`<button class="imm-q"><img loading="lazy" src="${esc(x.thumbnail ? R.img(x.thumbnail) : R.placeholderArt(x.title))}" alt=""><span><span class="t">${esc(x.title)}</span><span class="s">${esc(R.artistNames(x))}</span></span><span class="d">${R.fmt(x.duration)}</span></button>`);
          row.onclick = () => P.playAt(P.index + 1 + j);
          row.oncontextmenu = (e) => { e.preventDefault(); R.trackMenu(e, x); };
          box.appendChild(row);
        });
        const keep = right.querySelector('.imm-queue') ? right.scrollTop : 0;
        right.classList.remove('synced');
        right.replaceChildren(box);
        right.scrollTop = keep;
        shownFor = t;
        return;
      }
      if (shownFor === t) return;
      shownFor = t;
      const my = ++token;
      right.innerHTML = '<div class="loading"><div class="spinner"></div></div>';
      right.scrollTop = 0;
      const ly = await R.buildLyrics(t);
      if (my !== token || !isOpen()) return;
      right.replaceChildren(ly.el);
      right.classList.toggle('synced', !!ly.onTime);
      R.immOnTime = ly.onTime;
      ly.onTime?.(audio.currentTime);
    }
    // The background is the artwork reduced to a handful of pixels, toned, and smoothly scaled back up: it looks like a
    // heavy blur but costs nothing to draw, where a real CSS blur over the whole window drags slower machines down.
    const washCache = new Map();
    const wash = (url) => {
      const tone = document.documentElement.dataset.theme === 'skyline' ? 'grey' : 'vivid';
      const key = tone + url;
      if (!washCache.has(key)) {
        washCache.set(key, new Promise((resolve) => {
          const img = new Image();
          img.crossOrigin = 'anonymous';
          img.onload = () => {
            try {
              const small = document.createElement('canvas');
              small.width = small.height = 7;
              const sx = small.getContext('2d', { willReadFrequently: true });
              sx.drawImage(img, 0, 0, 7, 7);
              const id = sx.getImageData(0, 0, 7, 7);
              const d = id.data;
              for (let i = 0; i < d.length; i += 4) {
                let [r, g, b] = [d[i], d[i + 1], d[i + 2]];
                const l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                if (tone === 'grey') {
                  r = g = b = l * 0.55;
                } else {
                  [r, g, b] = [l + (r - l) * 1.7, l + (g - l) * 1.7, l + (b - l) * 1.7].map((v) => Math.max(0, v) * 0.62);
                }
                d[i] = r; d[i + 1] = g; d[i + 2] = b;
              }
              sx.putImageData(id, 0, 0);
              // scale up in steps so the result has no visible grid
              let src = small;
              for (const n of [20, 64]) {
                const c = document.createElement('canvas');
                c.width = c.height = n;
                const cx = c.getContext('2d');
                cx.imageSmoothingQuality = 'high';
                cx.drawImage(src, 0, 0, n, n);
                src = c;
              }
              resolve(src.toDataURL('image/jpeg', 0.85));
            } catch { resolve(null); }
          };
          img.onerror = () => resolve(null);
          img.src = url;
        }));
        if (washCache.size > 40) washCache.delete(washCache.keys().next().value);
      }
      return washCache.get(key);
    };
    let washFor = null;
    const update = (t) => {
      const art = t ? (t.thumbnail ? R.img(t.thumbnail) : R.placeholderArt(t.title)) : '';
      $('#imm-art').src = art;
      washFor = art;
      if (art) wash(art).then((bg) => {
        if (washFor !== art) return;
        const ok = !!bg;
        $('.imm-bg').classList.toggle('raw', !ok); // couldn't read the picture: fall back to blurring it with CSS
        for (const id of ['#imm-bg1', '#imm-bg2']) $(id).style.backgroundImage = `url("${(bg || art).replace(/"/g, '%22')}")`;
      });
      $('#imm-title').textContent = t?.title || '';
      $('#imm-artist').textContent = t ? [R.artistNames(t), t.album?.name].filter(Boolean).join(' — ') : '';
      if (isOpen()) renderRight();
    };
    const open = () => {
      if (R.isMobile() || !cur() || !P.started || isOpen()) return;
      R.closeMenu();
      document.body.classList.add('immersive-open');
      el.setAttribute('aria-hidden', 'false');
      update(cur());
      shownFor = null;
      renderRight();
      $('#imm-close').focus({ preventScroll: true });
    };
    const close = () => {
      if (!isOpen()) return;
      document.body.classList.remove('immersive-open');
      el.setAttribute('aria-hidden', 'true');
      R.immOnTime = null;
      if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    };
    $('#btn-immersive').onclick = open;
    $('#imm-close').onclick = close;
    $('#imm-play').onclick = () => P.toggle();
    $('#imm-next').onclick = () => P.next(false);
    $('#imm-prev').onclick = () => P.prev();
    $('#imm-shuffle').onclick = () => P.toggleShuffle();
    $('#imm-repeat').onclick = () => P.cycleRepeat();
    $('#imm-like').onclick = () => cur() && R.toggleLike(cur(), $('#imm-like'));
    $('#imm-more').onclick = (e) => cur() && R.trackMenu(e.currentTarget, cur());
    $('#imm-art').onclick = () => setTab(tab === 'none' ? 'lyrics' : 'none');
    $$('.imm-tabs [data-imm]').forEach((b) => { b.onclick = () => setTab(b.dataset.imm); });
    $('#imm-fs').onclick = () => {
      if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
      else document.documentElement.requestFullscreen?.().catch(() => R.toast("This browser won't go full screen here"));
    };
    document.addEventListener('fullscreenchange', () => R.setIcon($('#imm-fs'), document.fullscreenElement ? 'fullscreenExit' : 'fullscreen'));
    // phones have their own full-screen player
    matchMedia('(max-width: 800px)').addEventListener('change', (e) => { if (e.matches) close(); });
    $$('.imm-tabs [data-imm]').forEach((b) => b.classList.toggle('active', b.dataset.imm === tab));
    el.classList.toggle('art-only', tab === 'none');
    return { open, close, update, isOpen, queueChanged: () => { if (isOpen() && tab === 'queue') renderRight(); } };
  })();

  // ------------------------------------------------------------------ right panel: queue / lyrics / related
  R.rightTab = null;
  let rightOverlay = 0;
  R.openRight = (tab) => {
    R.rightTab = tab;
    $('#rightbar').classList.remove('hidden');
    if (R.isMobile() && !rightOverlay) rightOverlay = R.pushOverlay(() => { rightOverlay = 0; R.closeRight(); });
    $$('.right-tabs [data-tab]').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    $('#btn-queue').classList.toggle('on', tab === 'queue');
    $('#btn-lyrics').classList.toggle('on', tab === 'lyrics');
    R.renderRight();
  };
  R.toggleRight = (tab) => (R.rightTab === tab ? R.closeRight() : R.openRight(tab));
  R.closeRight = () => {
    R.rightTab = null;
    R.onTime = null;
    $('#rightbar').classList.add('hidden');
    $('#btn-queue').classList.remove('on');
    $('#btn-lyrics').classList.remove('on');
    if (rightOverlay) { const id = rightOverlay; rightOverlay = 0; R.dropOverlay(id); }
  };
  $$('.right-tabs [data-tab]').forEach((b) => { b.onclick = () => R.openRight(b.dataset.tab); });
  $('#right-close').onclick = () => R.closeRight();

  const qItem = (t, i, current) => {
    const el = R.h(`<div class="q-item ${current ? 'current' : ''}"><img loading="lazy" src="${esc(R.img(t.thumbnail))}" alt=""><div><div class="t">${esc(t.title)}</div><div class="s">${esc(R.artistNames(t))}</div></div>${current ? '' : `<button class="icon-btn" title="Remove">${R.icon('close', 'small')}</button>`}</div>`);
    el.onclick = (e) => {
      if (e.target.closest('button')) { e.stopPropagation(); P.removeAt(i); return; }
      if (!current) P.playAt(i);
    };
    el.oncontextmenu = (e) => { e.preventDefault(); R.trackMenu(e, t); };
    return el;
  };

  let lyricsFor = null;
  /**
   * Fetches a song's lyrics and builds them: time-synced lines highlight and follow the song through onTime(seconds),
   * and clicking a line seeks to it. Returns { el, onTime } (onTime is null for unsynced or missing lyrics).
   */
  R.buildLyrics = async (t) => {
    let ly;
    try { ly = await R.api('Lyrics', { body: t }); } catch { ly = null; }
    if (!ly || (!ly.synced && !ly.plain)) return { el: R.h('<div class="empty lyrics-none"><h3>No lyrics</h3><p>We couldn\'t find lyrics for this song.</p></div>'), onTime: null };
    if (!ly.synced) {
      return { el: R.h(`<div class="lyrics plain">${ly.plain.split(/\r?\n/).map((l) => `<p>${esc(l) || '&nbsp;'}</p>`).join('')}<div class="lyrics-src">Lyrics: ${esc(ly.source || '')}</div></div>`), onTime: null };
    }
    const lines = [];
    for (const raw of ly.synced.split(/\r?\n/)) {
      const tags = [...raw.matchAll(/\[(\d+):(\d+(?:\.\d+)?)\]/g)];
      const text = raw.replace(/\[[^\]]*\]/g, '').trim();
      for (const m of tags) lines.push({ t: +m[1] * 60 + +m[2], text });
    }
    lines.sort((x, y) => x.t - y.t);
    const el = R.h(`<div class="lyrics">${lines.map((l, i) => `<p data-i="${i}">${esc(l.text || '♪')}</p>`).join('')}<div class="lyrics-src">Lyrics: ${esc(ly.source || '')}</div></div>`);
    const ps = $$('p', el);
    el.onclick = (e) => { const p = e.target.closest('p'); if (p) audio.currentTime = lines[+p.dataset.i].t; };
    let last = -2;
    const onTime = (time) => {
      let i = lines.findIndex((l) => l.t > time + 0.25) - 1;
      if (i === -2) i = lines.length - 1;
      if (i === last) return;
      last = i;
      ps.forEach((p, j) => { p.classList.toggle('cur', j === i); p.classList.toggle('past', j < i); p.style.setProperty('--d', Math.min(4, Math.abs(j - i))); });
      if (i >= 0 && el.isConnected) ps[i].scrollIntoView({ block: 'center', behavior: 'smooth' });
    };
    return { el, onTime };
  };
  R.renderRight = async () => {
    const box = $('#right-content');
    const tab = R.rightTab;
    if (!tab) return;
    R.onTime = null;
    const t = cur();
    if (tab === 'queue') {
      box.innerHTML = '';
      if (!t) { box.innerHTML = '<div class="empty">Your queue is empty</div>'; return; }
      box.appendChild(R.h('<div class="q-title">Now playing</div>'));
      box.appendChild(qItem(t, P.index, true));
      const upcoming = P.queue.slice(P.index + 1);
      const user = [];
      let k = 0;
      while (k < upcoming.length && upcoming[k]._user) user.push([upcoming[k], P.index + 1 + k++]);
      if (user.length) {
        box.appendChild(R.h('<div class="q-title">Next in queue</div>'));
        user.forEach(([x, i]) => box.appendChild(qItem(x, i, false)));
      }
      const rest = upcoming.slice(k, k + 100);
      if (rest.length) {
        const head = R.h(`<div class="row" style="justify-content:space-between"><div class="q-title">Next from: ${esc(P.context?.title || (P.radio ? 'Radio' : 'Queue'))}</div><button class="pill" style="font-size:12px">Clear</button></div>`);
        head.querySelector('button').onclick = () => P.clearUpcoming();
        box.appendChild(head);
        rest.forEach((x, j) => box.appendChild(qItem(x, P.index + 1 + k + j, false)));
      }
      if (P.radio) box.appendChild(R.h(`<div class="dim" style="padding:12px 6px;font-size:13px">${R.icon('radio', 'small')} Radio keeps adding songs as you listen.</div>`));
      return;
    }
    if (tab === 'lyrics') {
      if (!t) { box.innerHTML = '<div class="empty">Play something to see lyrics</div>'; return; }
      box.innerHTML = '<div class="loading"><div class="spinner"></div></div>';
      lyricsFor = t;
      const ly = await R.buildLyrics(t);
      if (lyricsFor !== t || R.rightTab !== 'lyrics') return;
      box.replaceChildren(ly.el);
      R.onTime = ly.onTime;
      ly.onTime?.(audio.currentTime);
      return;
    }
    if (tab === 'related') {
      if (!t) { box.innerHTML = '<div class="empty">Play something first</div>'; return; }
      box.innerHTML = '<div class="loading"><div class="spinner"></div></div>';
      try {
        if (t.videoId) {
          const shelves = await R.api('Related/' + t.videoId);
          if (cur() !== t) return;
          box.innerHTML = '';
          shelves.forEach((s) => {
            box.appendChild(R.h(`<div class="q-title">${esc(s.title || 'Related')}</div>`));
            s.items.slice(0, 20).forEach((c) => {
              const el = R.h(`<div class="q-item"><img loading="lazy" src="${esc(R.img(c.thumbnail))}" alt="" style="${c.type === 'artist' ? 'border-radius:50%' : ''}"><div><div class="t">${esc(c.title)}</div><div class="s">${esc(c.subtitle || '')}</div></div></div>`);
              el.onclick = () => (c.track ? P.playNext([c.track]) || R.toast('Playing next') : R.go(R.cardHref(c)));
              el.oncontextmenu = (e) => { e.preventDefault(); c.track ? R.trackMenu(e, c.track) : R.cardMenu(e, c); };
              box.appendChild(el);
            });
          });
          if (!shelves.length) box.innerHTML = '<div class="empty">Nothing related found</div>';
        } else {
          const st = await R.api('Radio', { body: { type: 'track', track: t } });
          box.innerHTML = '<div class="q-title">Similar songs</div>';
          st.tracks.forEach((x) => {
            const el = qItem(x, -1, false);
            el.querySelector('button')?.remove();
            el.onclick = () => { P.playNext([x]); R.toast('Playing next'); };
            box.appendChild(el);
          });
        }
      } catch (e) { box.innerHTML = `<div class="empty">${esc(e.message)}</div>`; }
    }
  };

  // ------------------------------------------------------------------ search box
  const sInput = $('#search-input');
  const sugg = $('#suggestions');
  let suggSel = -1;
  const showSugg = R.debounce(async (q) => {
    if (!q || q.length < 2 || document.activeElement !== sInput) { sugg.classList.add('hidden'); return; }
    try {
      const list = await R.api('Search/Suggestions?q=' + encodeURIComponent(q));
      if (sInput.value.trim() !== q) return;
      suggSel = -1;
      sugg.innerHTML = list.slice(0, 8).map((s) => `<button data-q="${esc(s)}">${R.icon('search', 'small')}<span>${esc(s)}</span></button>`).join('');
      sugg.classList.toggle('hidden', !list.length);
    } catch { sugg.classList.add('hidden'); }
  }, 200);
  const doSearch = R.debounce((q) => {
    const f = new URLSearchParams(location.hash.split('?')[1] || '').get('filter');
    if (q) R.go('#/search?q=' + encodeURIComponent(q) + (f ? '&filter=' + f : ''));
  }, 450);
  sInput.addEventListener('input', () => {
    const q = sInput.value.trim();
    showSugg(q);
    doSearch(q);
  });
  sInput.addEventListener('keydown', (e) => {
    const btns = $$('button', sugg);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      if (!btns.length) return;
      e.preventDefault();
      suggSel = (suggSel + (e.key === 'ArrowDown' ? 1 : -1) + btns.length) % btns.length;
      btns.forEach((b, i) => b.classList.toggle('sel', i === suggSel));
      sInput.value = btns[suggSel].dataset.q;
    } else if (e.key === 'Enter') {
      sugg.classList.add('hidden');
      R.go('#/search?q=' + encodeURIComponent(sInput.value.trim()));
    } else if (e.key === 'Escape') {
      sugg.classList.add('hidden');
    }
  });
  sInput.addEventListener('focus', () => { if (!location.hash.startsWith('#/search')) R.go('#/search' + (sInput.value ? '?q=' + encodeURIComponent(sInput.value) : '')); });
  sInput.addEventListener('blur', () => setTimeout(() => sugg.classList.add('hidden'), 150));
  sugg.addEventListener('mousedown', (e) => {
    const b = e.target.closest('button');
    if (!b) return;
    e.preventDefault();
    sInput.value = b.dataset.q;
    sugg.classList.add('hidden');
    R.go('#/search?q=' + encodeURIComponent(b.dataset.q));
  });

  // ------------------------------------------------------------------ misc chrome
  const createPlaylist = async () => {
    const name = await R.prompt('Create playlist', { value: `My Playlist #${R.state.playlists.length + 1}`, label: 'Name' });
    if (!name) return;
    try {
      const p = await R.api('Playlists', { body: { name } });
      await R.refreshPlaylists();
      R.go('#/playlist/' + p.id);
    } catch (e) { R.fail(e); }
  };
  R.themeModal = () => {
    const swatch = (t) => {
      if (t.dynamic) return '<span class="sw sw-art"><i></i><i></i><i></i></span>';
      if (t.style === 'skyline') return '<span class="sw sw-sky"><b>wave.form</b></span>';
      if (t.style === 'waveform') return '<span class="sw sw-wave"><b>wave<em>.</em>form</b><i></i></span>';
      const { h, c } = t.custom ? customThemeSeed() : t.seed;
      const k = c < 0.02 ? 0 : 1;
      return `<span class="sw" style="background:oklch(0.2 ${0.012 * k} ${h})"><i style="background:oklch(0.84 ${Math.min(c, 0.17)} ${h})"></i><i style="background:oklch(0.4 ${Math.min(c, 0.11)} ${h})"></i><i style="background:oklch(0.34 ${Math.min(c, 0.045)} ${h})"></i></span>`;
    };
    const m = R.modal(`<h2>Theme</h2><div class="theme-grid">${R.THEMES.map((t) => `<button type="button" class="theme-card" data-id="${t.id}">${swatch(t)}<span class="tn">${esc(t.name)}</span>${t.desc ? `<span class="td">${esc(t.desc)}</span>` : ''}</button>`).join('')}</div>
      <div class="wave-opts"><div class="label">Signal colour</div><div class="chips accent-mode">
        ${R.WAVE_ACCENTS.map((a) => `<button type="button" class="pill" data-wave="${a.id}"><span class="dot" style="background:${a.hex}"></span>${esc(a.name)}</button>`).join('')}
        <button type="button" class="pill" data-wave="artwork">${R.icon('music')}Artwork colours</button>
        <label class="pill" data-wave="custom" title="Choose a colour"><span class="dot"></span>Custom colour<input type="color" aria-label="Custom signal colour"></label>
      </div></div>
      <div class="custom-theme-opts"><div class="label">Signature colour</div><label class="pill custom-color-chip"><span class="dot"></span>Choose a colour<input type="color" aria-label="Custom theme colour"></label></div>
      <div class="wall-opts"><div class="label">Accent</div><div class="accent-opts">
        <div class="chips accent-mode">
          <button type="button" class="pill" data-accent="artwork">${R.icon('music')}Artwork colours</button>
          <label class="pill" data-accent="custom" title="Choose a colour"><span class="dot"></span>Custom colour<input type="color" aria-label="Custom accent colour"></label>
        </div>
        <div class="sky-accents"><button type="button" class="auto" data-accent="sky" title="Time of day"></button>
        ${R.SKY_ACCENTS.map((a) => `<button type="button" data-accent="${a.id}" title="${esc(a.name)}" style="--c:rgb(${a.rgb.join(',')})"></button>`).join('')}
      </div></div><div class="label" style="margin-top:16px">Wallpaper</div><div class="chips" style="margin:8px 0 0">
        <button type="button" class="pill" data-wall="skyline">Skyline photos</button>
        <button type="button" class="pill" data-wall="artwork">Now playing</button>
        <button type="button" class="pill" data-wall="custom">Your photo…</button>
        <button type="button" class="pill" data-wall="none">None</button>
      </div><input type="file" accept="image/*" hidden></div>
      <div class="actions"><button class="btn white" data-x>Done</button></div>`, { wide: true });
    const sync = () => {
      $$('.theme-card', m).forEach((b) => b.classList.toggle('active', b.dataset.id === R.theme.prefs.theme));
      m.querySelector('.wall-opts').classList.toggle('hidden', themeDef().style !== 'skyline');
      m.querySelector('.wave-opts').classList.toggle('hidden', themeDef().style !== 'waveform');
      $$('[data-wave]', m).forEach((b) => b.classList.toggle('active', b.dataset.wave === (R.theme.prefs.waveAccent || 'signal')));
      wavePicker.value = R.theme.prefs.waveColor || R.WAVE_ACCENTS[0].hex;
      m.querySelector('[data-wave=custom] .dot').style.background = `rgb(${readableAccent(wavePicker.value).join(',')})`;
      m.querySelector('.custom-theme-opts').classList.toggle('hidden', !themeDef().custom);
      const themePicker = m.querySelector('.custom-color-chip input');
      themePicker.value = R.theme.prefs.customColor || '#e58cff';
      m.querySelector('.custom-color-chip .dot').style.background = themePicker.value;
      const sw = m.querySelector('.theme-card[data-id="custom"] .sw');
      const { h, c } = customThemeSeed();
      sw.style.background = `oklch(0.2 0.012 ${h})`;
      sw.children[0].style.background = `oklch(0.84 ${Math.min(c, 0.17)} ${h})`;
      sw.children[1].style.background = `oklch(0.4 ${Math.min(c, 0.11)} ${h})`;
      sw.children[2].style.background = `oklch(0.34 ${Math.min(c, 0.045)} ${h})`;
      $$('[data-wall]', m).forEach((b) => b.classList.toggle('active', b.dataset.wall === wallMode()));
      $$('[data-accent]', m).forEach((b) => b.classList.toggle('active', b.dataset.accent === (R.theme.prefs.accent || 'hot')));
      const custom = R.theme.prefs.accentColor || DEFAULT_ACCENT;
      picker.value = custom;
      m.querySelector('.accent-opts .accent-mode .dot').style.background = `rgb(${readableAccent(custom).join(',')})`;
    };
    const picker = m.querySelector('.accent-opts input[type=color]');
    const wavePicker = m.querySelector('.wave-opts input[type=color]');
    m.querySelector('.wave-opts').onclick = (e) => {
      const b = e.target.closest('[data-wave]');
      if (!b) return;
      R.theme.set({ waveAccent: b.dataset.wave });
      sync();
    };
    wavePicker.oninput = () => { R.theme.set({ waveAccent: 'custom', waveColor: wavePicker.value }); sync(); };
    m.querySelector('.custom-color-chip input').oninput = (e) => {
      R.theme.set({ theme: 'custom', customColor: e.currentTarget.value });
      sync();
    };
    m.querySelector('.accent-opts').onclick = (e) => {
      const b = e.target.closest('[data-accent]');
      if (!b) return;
      // the custom chip is a label: the click also opens the colour picker; choosing it alone reuses the last colour
      R.theme.set({ accent: b.dataset.accent });
      sync();
    };
    picker.oninput = () => { R.theme.set({ accent: 'custom', accentColor: picker.value }); sync(); };
    m.querySelector('.theme-grid').onclick = (e) => {
      const b = e.target.closest('.theme-card');
      if (b) { R.theme.set({ theme: b.dataset.id }); sync(); }
    };
    const file = m.querySelector('input[type=file]');
    m.querySelector('.wall-opts .chips').onclick = (e) => {
      const b = e.target.closest('[data-wall]');
      if (!b) return;
      if (b.dataset.wall === 'custom') { file.click(); return; }
      R.theme.set({ wallpaper: b.dataset.wall });
      sync();
    };
    file.onchange = () => {
      const f = file.files[0];
      if (!f) return;
      const url = URL.createObjectURL(f);
      const img = new Image();
      img.onload = () => {
        // keep it small enough for the browser's storage
        const scale = Math.min(1, 1920 / Math.max(img.naturalWidth, img.naturalHeight));
        const c = document.createElement('canvas');
        c.width = Math.round(img.naturalWidth * scale);
        c.height = Math.round(img.naturalHeight * scale);
        c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
        URL.revokeObjectURL(url);
        try {
          localStorage.setItem('resonance_wallpaper', c.toDataURL('image/jpeg', 0.8));
          R.theme.set({ wallpaper: 'custom' });
          sync();
        } catch { R.toast('That picture is too large to keep in this browser', 'err'); }
      };
      img.onerror = () => { URL.revokeObjectURL(url); R.toast("That file isn't a picture this browser can read", 'err'); };
      img.src = url;
    };
    m.querySelector('[data-x]').onclick = () => R.closeModal();
    sync();
  };

  $('#new-playlist').onclick = createPlaylist;
  $('#m-create').onclick = (e) => R.menu(e.currentTarget, [
    { label: 'Playlist', icon: 'playlistAdd', action: createPlaylist },
    { label: 'Mix studio', icon: 'mix', action: () => R.go('#/studio') },
    { label: 'Blend with a friend', icon: 'blend', action: () => R.go('#/blend') },
    { label: 'Import playlists', icon: 'import', action: () => R.go('#/import') },
  ]);
  $('#user-btn').onclick = (e) => R.menu(e.currentTarget, [
    { html: `${R.avatar(R.state.me, 40)}<div class="grow"><div class="t">${esc(R.state.me.name)}</div><div class="s">${R.state.me.isAdmin ? 'Administrator' : 'Signed in'}</div></div>` },
    '-',
    ...(R.isMobile() ? [
      { label: 'Explore', icon: 'explore', action: () => R.go('#/explore') },
      { label: 'Your stats', icon: 'graph', action: () => R.go('#/stats') },
      { label: 'Recently played', icon: 'history', action: () => R.go('#/history') },
      R.state.me.canDownload || R.state.me.isAdmin ? { label: 'Downloads', icon: 'download', action: () => R.go('#/downloads') } : null,
      '-',
    ] : []),
    { label: 'Theme', icon: 'palette', action: () => R.themeModal() },
    { label: 'Your Jellyfin profile', icon: 'person', action: () => R.openJellyfin('#/userprofile?userId=' + encodeURIComponent(R.normId(R.state.me.id)), true) },
    { label: 'Open Jellyfin', icon: 'export', action: () => R.openJellyfin('') },
    R.state.me?.isAdmin ? { label: 'wave.form settings', icon: 'edit', action: () => R.openJellyfin('#/configurationpage?name=Resonance') } : null,
    ...(window.ResonanceNative ? [
      '-',
      window.ResonanceNative.hasSettings ? { label: 'App settings', icon: 'edit', action: () => window.ResonanceNative.openSettings().catch(R.fail) } : null,
      { label: 'Change server', icon: 'globe', action: () => window.ResonanceNative.changeServer().catch(R.fail) },
    ] : []),
    '-',
    { label: 'Sign out', icon: 'logout', action: () => R.logout() },
  ]);

  /** Opens Jellyfin's own web app: in the browser from the Resonance apps (they only show Resonance). */
  R.openJellyfin = (hash, newTab = false) => {
    const url = R.server + '/web/' + hash;
    if (window.ResonanceNative?.openExternal) window.ResonanceNative.openExternal(url).catch(R.fail);
    else if (newTab) window.open(url, '_blank', 'noopener');
    else location.href = url;
  };

  // ------------------------------------------------------------------ boot
  async function start() {
    R.auth = R.auth || findAuth();
    if (!R.auth) return showLogin();
    try {
      R.state.me = await R.api('Me');
    } catch (e) {
      if (e.status !== 401) {
        document.body.innerHTML = `<div class="empty"><h3>wave.form is unavailable</h3><p>${esc(e.message)}</p></div>`;
      }
      return;
    }
    $('#login').classList.add('hidden');
    $('#app').classList.remove('hidden');
    $('#user-btn').innerHTML = `${R.avatar(R.state.me, 28)}<span>${esc(R.state.me.name)}</span>`;
    $('#user-btn').title = 'Account';
    $('#nav-downloads').classList.toggle('hidden', !R.state.me.canDownload && !R.state.me.isAdmin);
    hydrateIcons();
    await restore();
    R.refreshPlaylists();
    render();
  }

  hydrateIcons();
  document.addEventListener('error', (e) => {
    if (e.target.tagName !== 'IMG') return;
    if ((e.target.id === 'np-art' || e.target.id === 'fp-art') && cur()) { e.target.src = R.placeholderArt(cur().title); return; }
    e.target.classList.add('broken');
  }, true);
  R.start = start;
})();
