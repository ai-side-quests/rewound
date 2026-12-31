// Share images. The app sends {type: "card", card, format, data}; this draws that one card at its exact size and
// answers {type: "drawn", ok} once it's on screen, so the app can capture it. Library text always goes in as text.
(() => {
  'use strict';

  const host = window.chrome && window.chrome.webview;
  const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
  const nf = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
  // Whole numbers. An exact half goes to the even one, like the app's own numbers, so Home and these pages never differ by 1.
  const round = x => { const n = Math.round(x); return n - x === 0.5 && n % 2 !== 0 ? n - 1 : n; };
  const N = x => nf.format(round(x));
  const count = (n, word) => `${N(n)} ${round(n) === 1 ? word : word + 's'}`;
  const pad = n => String(n).padStart(2, '0');
  const date = iso => { const d = new Date(iso); return `${pad(d.getMonth() + 1)}/${pad(d.getDate())}/${d.getFullYear()}`; };

  function h(tag, props, ...kids) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v == null || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'style') for (const [p, x] of Object.entries(v)) el.style.setProperty(p, x);
      else el.setAttribute(k, v);
    }
    for (const k of kids.flat(Infinity)) {
      if (k == null || k === false) continue;
      el.append(k instanceof Node ? k : document.createTextNode(String(k)));
    }
    return el;
  }

  // The double triangle from the app icon.
  function mark(cls, box) {
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('viewBox', box);
    if (cls) svg.setAttribute('class', cls);
    svg.setAttribute('aria-hidden', 'true');
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', 'M2 30 L46 4 L46 56 Z M50 30 L94 4 L94 56 Z');
    svg.append(p);
    return svg;
  }

  // ------------------------------------------------------------------ the cards

  // Each returns [mood, content] or null when the report has nothing for it.
  const cards = {
    summary(r, sq) {
      const t = r.totals;
      const who = r.profile ? `${r.profile}'s` : 'My';
      const what = r.kind === 'allTime' ? 'all-time' : r.year;
      return ['hero', [
        h('p', { class: 'kicker' }, 'Rewound'),
        sq ? h('h1', null, `${who} ${what} Rewind`) : h('h1', null, `${who} ${what}`, h('br'), 'Rewind'),
        h('div', null, h('span', { class: 'badge' }, r.kind === 'allTime' ? `Up to ${date(r.upTo)}` : soFar(r) ? `So far, as of ${date(r.period.to)}` : 'Year in review')),
        h('div', { class: 'figs' },
          fig(N(t.minutes), 'minutes'), fig(N(t.plays), t.plays === 1 ? 'play' : 'plays'),
          fig(N(t.songs), t.songs === 1 ? 'song' : 'songs'), fig(N(t.artists), t.artists === 1 ? 'artist' : 'artists')),
        h('div', { class: 'pair' },
          short('Top songs', r.topSongs.slice(0, 5).map(s => s.title)),
          short('Top artists', r.topArtists.slice(0, 5).map(s => s.title))),
        r.mode === 'firstYear' && h('p', { class: 'fine' }, `Rewound's first year: these count the songs added in ${r.year}${servicesIn(r) && `, and ${servicesIn(r)}`}.`),
      ]];
    },

    songs(r, sq) {
      if (!r.topSongs.length) return null;
      return ['pink', [
        h('p', { class: 'kicker' }, `Top songs · ${when(r)}`),
        h('h2', null, 'My top songs'),
        from(r) && h('p', { class: 'sub' }, from(r)),
        rows(r.topSongs.slice(0, sq ? 5 : 10), i => i.subtitle),
      ]];
    },

    artists(r, sq) {
      if (!r.topArtists.length) return null;
      const [top, ...rest] = r.topArtists.slice(0, sq ? 5 : 10);
      return ['green', [
        h('p', { class: 'kicker' }, `Top artists · ${when(r)}`),
        h('h2', null, 'My top artists'),
        from(r) && h('p', { class: 'sub' }, from(r)),
        h('div', { class: 'rows' },
          h('div', { class: 'lead' }, h('div', { class: 'rk' }, '1'),
            h('div', { style: { 'min-width': '0' } }, h('div', { class: 't ell' }, top.title), h('div', { class: 's ell' }, top.subtitle)),
            plays(top)),
          rest.length > 0 && rows(rest, i => i.subtitle, true)),
      ]];
    },

    genres(r, sq) {
      if (!r.topGenres.length) return null;
      const g = r.topGenres.slice(0, 5);
      const max = Math.max(...g.map(x => x.plays), 1);
      return ['cyan', [
        h('p', { class: 'kicker' }, `Top genres · ${when(r)}`),
        h('h2', null, 'My top genres'),
        from(r) && h('p', { class: 'sub' }, from(r)),
        rows(g, i => i.subtitle, false, i => h('div', { class: 'bar', style: { width: `${Math.max(3, i.plays / max * 100)}%` } }), 'roomy'),
      ]];
    },

    months(r, sq) {
      const ms = r.byMonth || [];
      if (!ms.some(m => m.minutes > 0)) return null;
      const peak = ms.reduce((a, b) => b.minutes > a.minutes ? b : a);
      const top = niceTop(peak.minutes);
      const lines = [0.25, 0.5, 0.75, 1].map(f => h('div', { class: 'gridline', style: { bottom: `${f * 100}%` } }));
      const estimated = ms.some(m => m.estimated && m.minutes > 0);
      return ['amber', [
        h('p', { class: 'kicker' }, `My year by month · ${r.year}`),
        h('h2', null, `${MONTHS[peak.month - 1]} was my biggest month`),
        h('p', { class: 'sub' }, `${count(peak.minutes, 'minute')} in ${MONTHS[peak.month - 1]}. Minutes listened each month.`),
        h('div', { class: 'chart' },
          h('div', { class: 'cols' }, lines, ms.map(m => {
            const pct = m.minutes / top * 100;
            return h('div', { class: 'col' },
              h('i', { style: { height: `${pct}%` } }),
              m === peak && h('em', { style: { bottom: `calc(${pct}% + 10px)` } }, N(m.minutes)));
          })),
          h('div', { class: 'months' }, ms.map(m => h('span', null, MONTHS[m.month - 1].slice(0, sq ? 1 : 3))))),
        estimated && h('p', { class: 'fine' }, 'Some months are estimates: plays between two snapshots are spread over the days in between.'),
      ]];
    },
  };

  // ------------------------------------------------------------------ comparing with friends (data: {year, pair} or {year, group})

  Object.assign(cards, {
    pair(d, sq) {
      const p = d.pair;
      const side = (name, song, artist, minutes) => h('div', { class: 'side' },
        h('h3', { class: 'ell' }, name),
        h('p', { class: 'lbl' }, '#1 song'), h('div', { class: 'big ell' }, song ? song.title : '—'), song && h('div', { class: 's ell' }, song.artist),
        h('p', { class: 'lbl' }, '#1 artist'), h('div', { class: 'big ell' }, artist ? artist.name : '—'),
        h('p', { class: 'lbl' }, 'Minutes'), h('div', { class: 'big' }, N(minutes)));
      const shared = p.sharedArtists.slice(0, sq ? 4 : 8);
      return ['hero', [
        h('p', { class: 'kicker' }, `Taste match · ${d.year}`),
        h(sq ? 'h2' : 'h1', { class: 'ell2' }, `${p.a} & ${p.b}`),
        h('div', { class: 'match' }, h('b', null, String(p.matchPercent), h('small', null, '%')), h('span', null, 'taste match')),
        h('div', { class: 'duo' }, side(p.a, p.topSongA, p.topArtistA, p.minutesA), side(p.b, p.topSongB, p.topArtistB, p.minutesB)),
        h('div', { class: 'both' },
          h('h3', null, shared.length ? 'Both love' : 'No artists in common in their top 50s'),
          shared.length > 0 && h('div', { class: 'chips' }, shared.map(a => h('span', { class: 'chip' }, a)))),
      ]];
    },

    group(d, sq) {
      const g = d.group;
      const lead = g.byMinutes.slice(0, sq ? 5 : 10);
      const max = Math.max(...lead.map(r => r.value), 1);
      // A square card has room for the favorites only when the leaderboard is short.
      const fav = g.sharedFavorites.slice(0, sq ? (lead.length <= 4 ? 6 : 0) : 8);
      return ['green', [
        h('p', { class: 'kicker' }, `The ${g.tops.length} of us · ${d.year}`),
        h('h2', null, `Our ${d.year} in music`),
        h('div', { class: 'rows' }, h('h3', { class: 'lbl' }, 'Minutes listened'), lead.map((r, k) => h('div', { class: 'row' },
          h('div', { class: k === 0 ? 'rk one' : 'rk' }, String(k + 1)),
          h('div', { style: { 'min-width': '0' } }, h('div', { class: 't ell' }, r.name),
            h('div', { class: 'bar', style: { width: `${Math.max(3, r.value / max * 100)}%` } })),
          h('div', { class: 'n' }, h('b', null, N(r.value)), h('span', null, 'minutes'))))),
        h('div', { class: 'tiles2' },
          g.artistAnthem && h('div', { class: 'tile2' }, h('p', { class: 'lbl' }, 'Group anthem'),
            h('div', { class: 'big ell' }, g.artistAnthem.title), h('div', { class: 's' }, `In the top artists of ${g.artistAnthem.people.length} of ${g.tops.length}`)),
          g.bestMatch && h('div', { class: 'tile2' }, h('p', { class: 'lbl' }, 'Best match'),
            h('div', { class: 'big ell' }, `${g.bestMatch.a} & ${g.bestMatch.b}`), h('div', { class: 's' }, `${g.bestMatch.percent}% taste match`)),
          !sq && g.mostUnique && h('div', { class: 'tile2' }, h('p', { class: 'lbl' }, 'Most unique taste'),
            h('div', { class: 'big ell' }, g.mostUnique.name), h('div', { class: 's' }, `${g.mostUnique.averageMatch}% match on average`)),
          !sq && g.songAnthem && h('div', { class: 'tile2' }, h('p', { class: 'lbl' }, 'Group anthem song'),
            h('div', { class: 'big ell' }, g.songAnthem.title), h('div', { class: 's ell' }, g.songAnthem.artist || ''))),
        fav.length > 0 && h('div', { class: 'both' }, h('h3', null, 'Shared favorites'), h('div', { class: 'chips' }, fav.map(a => h('span', { class: 'chip' }, a.title)))),
      ]];
    },
  });

  // ------------------------------------------------------------------ building blocks

  // A year's Rewind says the year; the all-time one doesn't have one.
  const when = r => r.kind === 'allTime' ? 'All time' : String(r.year);

  const footNote = d => d.kind === 'allTime' ? 'All time' : d.period ? `${d.year}${soFar(d) ? ' so far' : ''}` : String(d.year);

  const soFar = r => new Date(r.period.to) < new Date(r.year, 11, 31);

  const servicesIn = r => (r.streaming || []).map(s => s.service).join(' and ');

  const from = r => ({
    year: '',
    exact: `From the songs I added in ${r.year}${servicesIn(r) && `, and ${servicesIn(r)}`}`,
    allTime: 'By all-time plays',
  })[r.topListsFrom] || '';

  const fig = (value, label) => h('div', { class: 'fig' }, h('b', null, value), h('span', null, label));

  const short = (title, items) => h('div', { style: { 'min-width': '0' } },
    h('h3', null, title),
    h('ol', null, items.map((x, k) => h('li', null, h('b', null, String(k + 1)), h('span', { class: 'ell' }, x)))));

  const plays = i => h('div', { class: 'n' }, h('b', null, N(i.plays)), h('span', null, i.plays === 1 ? 'play' : 'plays'));

  function rows(items, sub, inner, extra, cls) {
    return h('div', { class: inner ? null : `rows ${cls || ''}` }, items.map(i => h('div', { class: 'row' },
      h('div', { class: i.rank === 1 ? 'rk one' : 'rk' }, String(i.rank)),
      h('div', { style: { 'min-width': '0' } }, h('div', { class: 't ell' }, i.title), h('div', { class: 's ell' }, sub(i)), extra && extra(i)),
      plays(i))));
  }

  function niceTop(max) {
    if (max <= 0) return 1;
    const p = Math.pow(10, Math.floor(Math.log10(max)));
    for (const m of [1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10]) if (m * p >= max * 1.08) return m * p;
    return 10 * p;
  }

  // ------------------------------------------------------------------ drawing

  function draw(m) {
    const sq = m.format === 'square';
    const made = cards[m.card] && cards[m.card](m.data, sq);
    const root = document.getElementById('card');
    if (!made) {
      root.replaceChildren();
      return false;
    }
    const [mood, content] = made;
    const el = h('div', { class: `card ${sq ? 'square' : 'story'} m-${mood}` }, mark('mark', '0 0 86 48'), content,
      h('div', { class: 'foot' }, mark(null, '0 0 96 60'), h('b', null, 'Rewound'), footNote(m.data)));
    root.replaceChildren(el);
    return true;
  }

  async function handle(m) {
    if (!m || m.type !== 'card') return;
    const ok = draw(m);
    await document.fonts.ready;
    requestAnimationFrame(() => requestAnimationFrame(() => {
      if (host) host.postMessage({ type: 'drawn', card: m.card, format: m.format, ok });
    }));
  }

  if (host) {
    host.addEventListener('message', e => handle(e.data));
    host.postMessage({ type: 'ready' });
  } else {
    window.share = { handle };   // for a test page in a browser
  }
})();
