// Rewind story pages. The app sends the year's report (the same JSON as "rewound wrapped"), or the all-time one
// ("rewound alltime"), and the theme's colors;
// this turns them into pages to flip through. Every name from the library goes in as text, never as HTML.
(() => {
  'use strict';

  const $ = id => document.getElementById(id);
  const host = window.chrome && window.chrome.webview;
  const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
  const SHORT = MONTHS.map(m => m.slice(0, 3));
  const nf = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
  const nf1 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 });

  // Whole numbers. An exact half goes to the even one, like the app's own numbers, so Home and these pages never differ by 1.
  const round = x => { const n = Math.round(x); return n - x === 0.5 && n % 2 !== 0 ? n - 1 : n; };
  const N = x => nf.format(round(x));
  // [a, b, c] -> [a, ', ', b, ' and ', c], for text or elements.
  const joined = xs => xs.flatMap((x, i) => i === 0 ? [x] : [i === xs.length - 1 ? ' and ' : ', ', x]);
  const count = (n, word, words) => `${N(n)} ${round(n) === 1 ? word : (words || word + 's')}`;
  const pad = n => String(n).padStart(2, '0');
  // The streaming services in a report, as "Spotify" (or '' without any), and where its minutes came from.
  const servicesIn = r => joined((r.streaming || []).map(s => s.service)).join('');
  // What's left out, as set in Settings: playlists, artists and songs, and holiday songs that were streamed.
  const leftOut = r => {
    const names = r.leftOut || [], holidays = (r.streaming || []).filter(s => s.holidayPlays > 0).map(s => s.service);
    if (!names.length && !holidays.length) return null;
    return h('div', { class: 'aside' }, 'Leaving out ',
      names.length > 0 && [...joined(names.map(n => h('b', null, n))), ` (${count(r.leftOutSongs, 'song')})`],
      names.length > 0 && holidays.length > 0 && ', and ',
      holidays.length > 0 && [h('b', null, 'holiday songs'), ` on ${joined(holidays).join('')}`],
      '. You can change this in Settings.');
  };
  const split = r => {
    const parts = r.streaming || [];
    if (!parts.length) return null;
    // Whole minutes, so the parts add up to the total above them.
    const library = Math.max(0, round(r.totals.minutes) - parts.reduce((n, s) => n + round(s.minutes), 0));
    return h('div', { class: 'aside' }, h('b', null, `${N(library)} minutes`), ' from your library, ',
      ...joined(parts.map(s => h('span', null, h('b', null, `${N(s.minutes)} minutes`), ` on ${s.service}`))), '.');
  };
  const date = iso => { const d = new Date(iso); return `${pad(d.getMonth() + 1)}/${pad(d.getDate())}/${d.getFullYear()}`; };
  const dateOnly = s => { const [y, m, d] = s.split('-'); return `${m}/${d}/${y}`; };
  const dateTime = iso => {
    const d = new Date(iso), h = d.getHours() % 12 || 12;
    return `${date(iso)} ${h}:${pad(d.getMinutes())} ${d.getHours() < 12 ? 'AM' : 'PM'}`;
  };

  // h('div', { class: 'x' }, 'text', child, [more]) — strings become text nodes.
  function h(tag, props, ...kids) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v == null || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'style') for (const [p, x] of Object.entries(v)) el.style.setProperty(p, x);
      else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
      else el.setAttribute(k, v === true ? '' : v);
    }
    add(el, kids);
    return el;
  }
  function add(el, kids) {
    for (const k of kids.flat(Infinity)) {
      if (k == null || k === false) continue;
      el.append(k instanceof Node ? k : document.createTextNode(String(k)));
    }
  }
  const rise = (el, d) => { el.classList.add('rise'); el.style.setProperty('--d', d); return el; };

  // The double triangle from the app icon.
  function mark() {
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('viewBox', '0 0 86 48');   // cropped, so it sits in the corner without spilling past the page
    svg.setAttribute('class', 'mark');
    svg.setAttribute('aria-hidden', 'true');
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', 'M2 30 L46 4 L46 56 Z M50 30 L94 4 L94 56 Z');
    svg.append(p);
    return svg;
  }

  // ------------------------------------------------------------------ state

  let report = null, pages = [], index = 0;

  function show(i, quiet) {
    if (!pages.length) return;
    index = Math.max(0, Math.min(pages.length - 1, i));
    const p = pages[index];
    const el = h('section', { class: `page m-${p.mood}`, 'aria-label': p.label }, mark());
    add(el, p.render());
    $('stage').replaceChildren(el);
    hideTip();

    const segs = $('progress').children;
    for (let k = 0; k < segs.length; k++) {
      segs[k].className = k === index ? 'on' : k < index ? 'done' : '';
      segs[k].setAttribute('aria-current', k === index ? 'step' : 'false');
    }
    $('prev').disabled = index === 0;
    $('next').disabled = index === pages.length - 1;
    $('where').textContent = `${index + 1} of ${pages.length} · ${p.label}`;
    if (host) {
      if (!quiet) host.postMessage({ type: 'page', id: p.id });
      requestAnimationFrame(() => host.postMessage({ type: 'shown', id: p.id }));
    }
  }

  function load(r, startId) {
    report = r;
    pages = build(r);
    $('progress').replaceChildren(...pages.map((p, k) =>
      h('button', { type: 'button', title: p.label, 'aria-label': `Page ${k + 1}: ${p.label}`, onclick: () => show(k) })));
    if (host) host.postMessage({ type: 'pages', ids: pages.map(p => p.id) });
    const at = pages.findIndex(p => p.id === startId);
    show(at >= 0 ? at : 0, true);
  }

  // A page with no Rewind: loading, nothing yet, or an error.
  function message(m) {
    report = null; pages = [];
    $('progress').replaceChildren();
    $('prev').disabled = $('next').disabled = true;
    $('where').textContent = '';
    const el = h('section', { class: `page message m-${m.mood || 'hero'}` }, mark(),
      m.kicker && rise(h('p', { class: 'kicker' }, m.kicker), 0),
      rise(h('h2', null, m.title || ''), 1),
      m.text && rise(h('p', { class: 'lede' }, m.text), 2));
    $('stage').replaceChildren(el);
    if (host) requestAnimationFrame(() => host.postMessage({ type: 'shown' }));
  }

  function theme(t) {
    const root = document.documentElement.style;
    for (const [k, v] of Object.entries(t.vars || {})) root.setProperty(`--${k}`, v);
    document.body.classList.toggle('grid', !!t.grid);
    document.body.classList.toggle('still', t.motion === false);
    document.documentElement.style.colorScheme = t.dark ? 'dark' : 'light';
  }

  function handle(m) {
    if (!m || typeof m !== 'object') return;
    if (m.type === 'theme') theme(m);
    else if (m.type === 'report') load(m.report, m.page);
    else if (m.type === 'message') message(m);
    else if (m.type === 'go') { const at = pages.findIndex(p => p.id === m.page); if (at >= 0) show(at); }
  }

  // ------------------------------------------------------------------ the pages

  function build(r) {
    if (r.kind === 'allTime') return buildAllTime(r);
    const out = [];
    const page = (id, label, mood, render) => out.push({ id, label, mood, render });
    const first = r.mode === 'firstYear';
    const year = r.year;
    const to = new Date(r.period.to);
    const sofar = to < new Date(year, 11, 31);
    const who = r.profile ? `${r.profile}'s` : 'Your';
    const t = r.totals;
    const streamed = servicesIn(r);
    const byMonth = (r.byMonth || []).filter(m => m.plays > 0 || m.minutes > 0);
    const listFrom = {
      year: `By plays in ${year}${streamed && `, ${streamed} included`}`,
      exact: `From the songs you added in ${year}${streamed && ` and your ${streamed} listening`}, by plays`,
      allTime: `By all-time plays: fewer than 10 songs were added in ${year}`,
    }[r.topListsFrom] || '';
    const compare = [...r.topSongs, ...r.topArtists].some(i => i.previousRank != null || i.isNew)
      ? ` Arrows compare with your ${year - 1} Rewind.` : '';

    // 1. Hello
    page('intro', 'Your Rewind', 'hero', () => [
      rise(h('p', { class: 'kicker' }, 'Rewound'), 0),
      rise(h('h1', null, `${who} ${year}`, h('br'), 'Rewind'), 1),
      rise(h('p', { class: 'lede' }, first
        ? `Your plays up to ${date(r.period.to)}. Rewound started counting this year, so this first Rewind counts the songs you added in ${year} exactly and shows your older favorites by all-time plays.${streamed && ` Everything you played on ${streamed} counts too.`}`
        : `Your plays from ${date(r.period.from)} to ${date(r.period.to)}${streamed && `, with your ${streamed} listening`}.`), 2),
      rise(h('p', null, h('span', { class: 'badge' }, sofar ? `So far, as of ${date(r.period.to)}` : 'Year in review')), 3),
      rise(leftOut(r), 3),
      h('p', { class: 'fine', style: { 'margin-top': 'auto' } }, 'Press the right arrow, or the button on the right, to start.'),
    ]);

    // 2. Minutes
    page('minutes', 'Minutes listened', 'pink', () => {
      const pct = t.minutesChangePercent;
      return [
        rise(h('p', { class: 'kicker' }, 'Minutes listened'), 0),
        rise(h('div', { class: 'huge' }, N(t.minutes), h('small', null, 'minutes')), 1),
        rise(h('p', { class: 'lede' }, first
          ? `On the songs you added in ${year}${streamed && `, and everything you played on ${streamed}`}. That's about ${count(t.hours, 'hour')} of music.`
          : `That's about ${count(t.hours, 'hour')}${t.hours >= 48 ? `, or ${nf1.format(t.hours / 24)} days,` : ''} of music.`), 2),
        pct != null && rise(h('p', { class: `delta ${pct >= 0 ? 'up' : 'down'}` }, `${pct >= 0 ? '▲' : '▼'} ${N(Math.abs(pct))}% compared with ${year - 1}`), 3),
        streamed && rise(split(r), 3),
        first && t.allTimeMinutesOfOlderSongs > 0 && rise(h('div', { class: 'aside' },
          'Older songs you still played add up to ', h('b', null, `${N(t.allTimeMinutesOfOlderSongs)} minutes`),
          ' over all time. Rewound started counting this year, so it can\'t tell which of those plays were in ', String(year), '. Next year it can.'), 3),
        h('div', { class: 'figs', style: { 'margin-top': 'auto', 'padding-top': '18px' } },
          fig(N(t.plays), t.plays === 1 ? 'play' : 'plays', 4),
          fig(N(t.songs), t.songs === 1 ? 'different song' : 'different songs', 5),
          fig(N(t.artists), t.artists === 1 ? 'different artist' : 'different artists', 6)),
      ];
    });

    // 3. The #1 song
    const top = r.topSongs[0];
    if (top) page('number-one', 'Your #1 song', 'violet', () => {
      const months = (r.byMonth || []).filter(m => m.topSong && m.topSong.key === top.key).length;
      const share = r.topListsFrom !== 'allTime' && t.minutes > 0 ? top.minutes / t.minutes * 100 : null;
      return [
        rise(h('p', { class: 'kicker' }, r.topListsFrom === 'allTime' ? 'Your most played song' : 'Your #1 song'), 0),
        h('div', { class: 'spot' },
          rise(h('div', { class: 'title', title: top.title }, top.title), 1),
          rise(h('div', { class: 'by' }, top.subtitle), 2)),
        h('div', { class: 'figs' },
          fig(N(top.plays), top.plays === 1 ? 'play' : 'plays', 3),
          fig(N(top.minutes), 'minutes', 4),
          share != null && fig(`${share >= 10 ? N(share) : nf1.format(share)}%`, 'of your minutes', 5),
          months > 0 && fig(N(months), months === 1 ? 'month at #1' : 'months at #1', 6)),
        r.topSongs.length > 1 && rise(h('div', { class: 'next5' }, 'Then: ',
          r.topSongs.slice(1, 5).map(s => h('span', null, h('b', null, `${s.rank}. ${s.title}`), ` · ${s.subtitle}`))), 7),
      ];
    });

    // 4–7. Top lists
    if (r.topSongs.length) page('songs', 'Top songs', 'pink', () => [
      head('Top songs', `Your top ${Math.min(10, r.topSongs.length)} songs`, listFrom + compare),
      list(r.topSongs.slice(0, 10), { compare: !!compare }),
    ]);
    if (r.topArtists.length) page('artists', 'Top artists', 'green', () => [
      head('Top artists', `Your top ${Math.min(10, r.topArtists.length)} artists`, listFrom + compare),
      list(r.topArtists.slice(0, 10), { compare: !!compare, lead: true }),
    ]);
    if (r.topAlbums.length) page('albums', 'Top albums', 'amber', () => [
      head('Top albums', `Your top ${Math.min(10, r.topAlbums.length)} albums`, listFrom),
      list(r.topAlbums.slice(0, 10), {}),
    ]);
    if (r.topGenres.length) page('genres', 'Top genres', 'cyan', () => [
      head('Top genres', `Your top ${Math.min(5, r.topGenres.length)} genres`, listFrom),
      list(r.topGenres.slice(0, 5), { lead: true, one: true }),
    ]);
    if (first && r.topListsFrom !== 'allTime' && r.allTimeFavorites && r.allTimeFavorites.length) page('favorites', 'All-time favorites', 'violet', () => [
      head('All-time favorites', 'Still on repeat', `Older songs you played in ${year}, by all-time plays. From next year, these count by year too.`),
      list(r.allTimeFavorites.slice(0, 10), {}),
    ]);

    // 8–10. The year by month
    // When every month is an estimate (the usual first year), say so once instead of on every month.
    const allEstimated = byMonth.length > 0 && byMonth.every(m => m.estimated);
    const someEstimated = byMonth.some(m => m.estimated) && !allEstimated;
    const estimatedWhy = 'These are estimates: plays between two snapshots are spread over the days in between.';

    if (byMonth.length) page('months', 'Your year by month', 'cyan', () => {
      const ms = r.byMonth;
      const peak = ms.reduce((a, b) => b.minutes > a.minutes ? b : a);
      return [
        head('Your year by month', `${MONTHS[peak.month - 1]} was your biggest month`,
          `Minutes listened each month. ${MONTHS[peak.month - 1]}: ${count(peak.minutes, 'minute')}.${allEstimated ? ` ${estimatedWhy}` : ''}`),
        columns(ms.map(m => ({
          short: SHORT[m.month - 1], value: m.minutes, est: someEstimated && m.estimated && m.minutes > 0,
          tip: [h('b', null, count(m.minutes, 'minute')), h('div', null, `${MONTHS[m.month - 1]} ${year}: ${count(m.plays, 'play')}`),
            m.topSong && h('div', { class: 'k' }, `Top song: ${m.topSong.title} · ${m.topSong.subtitle}`),
            m.estimated && m.minutes > 0 && h('div', { class: 'k' }, 'Estimated: a snapshot gap spans this month')],
        }))),
        someEstimated && h('div', { class: 'key' }, h('span', null, h('i'), 'Counted'), h('span', null, h('i', { class: 'est' }), 'Estimated (spread across a gap between snapshots)')),
      ];
    });

    if (byMonth.some(m => m.topSong)) page('month-tops', "Each month's #1", 'green', () => [
      head("Each month's #1", 'Your song of every month', `The song you played most each month, with its plays that month.${allEstimated ? ` ${estimatedWhy}` : ''}`),
      h('div', { class: 'tiles' }, r.byMonth.map((m, k) => rise(m.topSong
        ? h('div', { class: 'tile', title: `${m.topSong.title} · ${m.topSong.subtitle}` },
          h('div', { class: 'mo' }, MONTHS[m.month - 1]),
          h('div', { class: 't' }, m.topSong.title),
          h('div', { class: 's' }, m.topSong.subtitle),
          h('div', { class: 'fine' }, `${count(m.topSong.plays, 'play')}${someEstimated && m.estimated ? ' (estimated)' : ''}`))
        : h('div', { class: 'tile empty' }, h('div', { class: 'mo' }, MONTHS[m.month - 1]), h('div', { class: 't' }, 'No plays counted')), k + 1))),
    ]);

    const seasons = (r.seasons || []).filter(s => s.minutes > 0);
    if (r.songOfTheSummer || r.busiestWeek || seasons.length) page('highlights', 'Highlights', 'amber', () => {
      const most = Math.max(1, ...r.seasons.map(s => s.minutes));
      const w = r.busiestWeek;
      return [
        head('Highlights', `Your ${year} in seasons`, ''),
        h('div', { class: 'hl3' },
          r.songOfTheSummer && rise(h('div', { class: 'card' },
            h('p', { class: 'kicker' }, 'Song of the summer'),
            h('div', { class: 'big', title: r.songOfTheSummer.title }, r.songOfTheSummer.title),
            h('div', { class: 's' }, r.songOfTheSummer.subtitle),
            h('div', { class: 'fine' }, `${count(r.songOfTheSummer.plays, 'play')} in June, July and August`)), 1),
          w && rise(h('div', { class: 'card' },
            h('p', { class: 'kicker' }, 'Busiest week'),
            h('div', { class: 'big' }, `Week of ${dateOnly(w.start)}`),
            h('div', { class: 's' }, `${count(w.minutes, 'minute')}, ${count(w.plays, 'play')}`),
            w.estimated && h('div', { class: 'fine' }, 'Estimated: a gap between snapshots spans this week.')), 2),
          rise(h('div', { class: 'card seasons' }, r.seasons.map(s => h('div', null,
            h('p', { class: 'kicker' }, s.season),
            h('div', { class: 'big' }, N(s.minutes)),
            h('div', { class: 's' }, `minutes, ${count(s.plays, 'play')}`),
            h('div', { class: 'meter', role: 'img', 'aria-label': `${s.season}: ${count(s.minutes, 'minute')}` }, h('i', { style: { width: `${Math.max(2, s.minutes / most * 100)}%` } }))))), 3)),
      ];
    });

    // 11–15. Discoveries and the rest
    if (r.newDiscoveries.length) page('discoveries', 'New discoveries', 'green', () => [
      head('New discoveries', `${count(r.newDiscoveries.length, 'new artist')} in ${year}`, `Artists you'd never played ${streamed ? 'in your library ' : ''}before ${year}, by plays.`),
      list(r.newDiscoveries.slice(0, 10), { lead: true }),
    ]);

    const same = (a, b) => a.length === b.length && a.every((x, k) => x.key === b[k].key);
    if (r.bestNewAdditions.length && !same(r.bestNewAdditions.slice(0, 10), r.topSongs.slice(0, 10))) page('additions', 'Best new additions', 'pink', () => [
      head('Best new additions', `The best of what you added in ${year}`, `Songs added to your library in ${year}, by plays.`),
      list(r.bestNewAdditions.slice(0, 10), {}),
    ]);

    if (r.mostObsessed.length) page('obsessed', 'Most obsessed', 'violet', () => [
      head('Most obsessed', 'The songs you couldn\'t stop playing', 'Plays per day since each song was added, so a new favorite can beat an old one.'),
      list(r.mostObsessed.slice(0, 10).map(o => ({
        rank: o.rank, title: o.title, subtitle: `${o.subtitle} · ${count(o.plays, 'play')} since ${date(o.owned)}`,
        plays: o.playsPerDay, number: o.playsPerDay >= 1 ? nf1.format(o.playsPerDay) : nf1.format(o.playsPerDay * 7),
        unit: o.playsPerDay >= 1 ? 'plays a day' : 'plays a week',
      })), {}),
    ]);

    if (r.comebacks && r.comebacks.length) page('comebacks', 'Comebacks', 'amber', () => [
      head('Comebacks', 'Back on repeat', `Big in ${year} after a quiet ${year - 1}.`),
      list(r.comebacks.slice(0, 10), {}),
    ]);

    if (r.mostSkipped.length) page('skipped', 'Most skipped', 'cyan', () => [
      head('Most skipped', 'The songs you skipped most', 'Skips counted by your iPhone this year. Maybe it\'s time for a new playlist.'),
      list(r.mostSkipped.slice(0, 10).map(s => ({ ...s, subtitle: `${s.subtitle} · ${count(s.plays, 'play')}`, plays: s.skips || 0, number: N(s.skips || 0), unit: (s.skips || 0) === 1 ? 'skip' : 'skips' })), {}),
    ]);

    const d = r.discovery;
    if (d && d.months && d.months.some(m => m.newSongs > 0)) page('timeline', 'Discovery timeline', 'cyan', () => {
      const found = [];
      for (const a of r.newDiscoveries) {
        const m = d.months.find(x => x.newArtists.includes(a.title));
        if (m) found.push({ artist: a.title, month: m.month });
        if (found.length === 6) break;
      }
      const big = d.biggestMonth;
      return [
        head('Discovery timeline', big ? `${MONTHS[big.month - 1]} was your month for new music` : 'When you found new music',
          'Songs added to your library each month, from the dates iTunes keeps.'),
        columns(d.months.map(m => ({
          short: SHORT[m.month - 1], value: m.newSongs,
          tip: [h('b', null, count(m.newSongs, 'new song')), h('div', null, `${MONTHS[m.month - 1]} ${year}`),
            m.newArtists.length && h('div', { class: 'k' }, `New artists: ${m.newArtists.slice(0, 4).join(', ')}${m.newArtists.length > 4 ? ` and ${m.newArtists.length - 4} more` : ''}`)],
        })), { minTop: 4 }),
        h('div', { class: 'figs', style: { 'margin-top': '16px' } },
          fig(N(d.newSongs), d.newSongs === 1 ? 'new song' : 'new songs', 1),
          fig(N(d.newArtists), d.newArtists === 1 ? 'new artist' : 'new artists', 2),
          big && fig(MONTHS[big.month - 1], `${count(big.newSongs, 'song')}, ${count(big.newArtists.length, 'new artist')}`, 3)),
        found.length > 0 && rise(h('div', { class: 'chips' },
          found.map(f => h('span', { class: 'chip', title: `You found ${f.artist} in ${MONTHS[f.month - 1]}` }, h('b', null, MONTHS[f.month - 1]), f.artist))), 4),
      ];
    });

    // 16. Goodbye
    page('summary', 'Your year', 'hero', () => [
      rise(h('p', { class: 'kicker' }, sofar ? `${year} so far` : `${year} in review`), 0),
      rise(h('h2', null, sofar ? `That's your ${year} so far${r.profile ? `, ${r.profile}` : ''}` : `That was your ${year}${r.profile ? `, ${r.profile}` : ''}`), 1),
      h('div', { class: 'figs', style: { 'margin-top': '18px' } },
        fig(N(t.minutes), 'minutes', 2), fig(N(t.plays), 'plays', 3), fig(N(t.songs), 'songs', 4), fig(N(t.artists), 'artists', 5)),
      rise(topFives(r), 6),
      h('div', { class: 'notes' },
        (r.notes || []).map(n => h('p', null, n)),
        h('p', null, `Made with Rewound on ${dateTime(r.generatedAt)} from your snapshots up to ${date(r.period.endSnapshotAt)}.`)),
    ]);

    return out;
  }

  // The all-time view. Pages it shares with a year's Rewind have the same ids, so switching stays on the page.
  function buildAllTime(r) {
    const out = [];
    const page = (id, label, mood, render) => out.push({ id, label, mood, render });
    const who = r.profile ? `${r.profile}'s` : 'Your';
    const t = r.totals;
    const finds = r.finds || [], years = r.years || [], mass = r.massAdditions || [];
    const since = date(r.countingSince);
    const streamed = servicesIn(r);
    const by = `By every play your iPhone and iTunes remember${streamed && `, and your ${streamed} listening`}`;

    page('intro', 'All time', 'hero', () => [
      rise(h('p', { class: 'kicker' }, 'Rewound'), 0),
      rise(h('h1', null, `${who} all-time`, h('br'), 'Rewind'), 1),
      rise(h('p', { class: 'lede' }, `Every play your iPhone and iTunes remember, up to ${date(r.upTo)}, ${streamed && `your ${streamed} listening, `}and when you found the music in your library.`), 2),
      rise(h('p', null, h('span', { class: 'badge' }, 'All time')), 3),
      rise(leftOut(r), 3),
      h('p', { class: 'fine', style: { 'margin-top': 'auto' } }, 'Press the right arrow, or the button on the right, to start.'),
    ]);

    page('minutes', 'Minutes listened', 'pink', () => [
      rise(h('p', { class: 'kicker' }, 'Minutes listened, all time'), 0),
      rise(h('div', { class: 'huge' }, N(t.minutes), h('small', null, 'minutes')), 1),
      rise(h('p', { class: 'lede' }, `That's about ${count(t.hours, 'hour')}${t.hours >= 48 ? `, or ${nf1.format(t.hours / 24)} days,` : ''} of music.`), 2),
      streamed && rise(split(r), 3),
      rise(h('div', { class: 'aside' }, 'Rewound took its first snapshot on ', h('b', null, since),
        '. Plays from before that count here too, but there\'s no telling which year they were in.'), 3),
      h('div', { class: 'figs', style: { 'margin-top': 'auto', 'padding-top': '18px' } },
        fig(N(t.plays), t.plays === 1 ? 'play' : 'plays', 4),
        fig(N(t.songs), t.songs === 1 ? 'different song' : 'different songs', 5),
        fig(N(t.artists), t.artists === 1 ? 'different artist' : 'different artists', 6)),
    ]);

    const top = r.topSongs[0];
    if (top) page('number-one', 'Your #1 song', 'violet', () => [
      rise(h('p', { class: 'kicker' }, 'Your #1 song of all time'), 0),
      h('div', { class: 'spot' },
        rise(h('div', { class: 'title', title: top.title }, top.title), 1),
        rise(h('div', { class: 'by' }, top.subtitle), 2)),
      h('div', { class: 'figs' },
        fig(N(top.plays), top.plays === 1 ? 'play' : 'plays', 3),
        fig(N(top.minutes), 'minutes', 4),
        r.topSongs.length > 1 && fig(N(top.plays - r.topSongs[1].plays), 'plays ahead of #2', 5)),
      r.topSongs.length > 1 && rise(h('div', { class: 'next5' }, 'Then: ',
        r.topSongs.slice(1, 5).map(s => h('span', null, h('b', null, `${s.rank}. ${s.title}`), ` · ${s.subtitle}`))), 6),
    ]);

    if (r.topSongs.length) page('songs', 'Top songs', 'pink', () => [
      head('Top songs, all time', `Your top ${Math.min(10, r.topSongs.length)} songs`, `${by}.`),
      list(r.topSongs.slice(0, 10), {}),
    ]);
    if (r.topArtists.length) page('artists', 'Top artists', 'green', () => [
      head('Top artists, all time', `Your top ${Math.min(10, r.topArtists.length)} artists`, `${by}.`),
      list(r.topArtists.slice(0, 10), { lead: true }),
    ]);
    if (r.topAlbums.length) page('albums', 'Top albums', 'amber', () => [
      head('Top albums, all time', `Your top ${Math.min(10, r.topAlbums.length)} albums`, `${by}.`),
      list(r.topAlbums.slice(0, 10), {}),
    ]);
    if (r.topGenres.length) page('genres', 'Top genres', 'cyan', () => [
      head('Top genres, all time', `Your top ${Math.min(5, r.topGenres.length)} genres`, `${by}.`),
      list(r.topGenres.slice(0, 5), { lead: true, one: true }),
    ]);

    // The recorded years next to each other: from the second one on.
    if (years.length > 1) page('years', 'Year by year', 'violet', () => {
      const whole = years.filter(y => !y.firstYear);
      const peak = (whole.length ? whole : years).reduce((a, b) => b.minutes > a.minutes ? b : a);
      const some = years.some(y => y.firstYear);
      return [
        head('Year by year', whole.length > 1 ? `${peak.year} was your biggest year` : 'Your years side by side', 'Minutes listened each year, as that year\'s Rewind counts them.'),
        columns(years.map(y => ({
          short: String(y.year), value: y.minutes, est: y.firstYear,
          tip: [h('b', null, count(y.minutes, 'minute')), h('div', null, `${y.year}${y.soFar ? ' so far' : ''}: ${count(y.plays, 'play')} of ${count(y.songs, 'song')}`),
            y.topSong && h('div', { class: 'k' }, `#1 song: ${y.topSong.title} · ${y.topSong.subtitle}`),
            y.topArtist && h('div', { class: 'k' }, `#1 artist: ${y.topArtist.title}`),
            y.firstYear && h('div', { class: 'k' }, `Only the songs added in ${y.year}${y.streamed ? `, and ${streamed}` : ''}: there's no snapshot from the start of it`)],
        }))),
        some && h('div', { class: 'key' }, h('span', null, h('i'), 'The whole year'), h('span', null, h('i', { class: 'est' }), `Only the songs added that year${years.some(y => y.firstYear && y.streamed) ? `, and ${streamed}` : ''} (no snapshot from its start)`)),
        h('div', { class: 'tiles', style: { flex: 'none', 'margin-top': '14px' } }, years.slice(-4).map((y, k) => rise(h('div', { class: `tile${y.topSong ? '' : ' empty'}` },
          h('div', { class: 'mo' }, `${y.year}${y.soFar ? ' so far' : ''}`),
          h('div', { class: 't', title: y.topSong && y.topSong.title }, y.topSong ? y.topSong.title : 'No #1 song'),
          y.topSong && h('div', { class: 's' }, y.topSong.subtitle),
          y.topArtist && h('div', { class: 'fine' }, `#1 artist: ${y.topArtist.title}`)), k + 2))),
      ];
    });

    // When the music was found.
    const songs = finds.reduce((n, f) => n + f.newSongs, 0), artists = finds.reduce((n, f) => n + f.newArtists, 0);
    const massNote = mass.length > 0 && rise(h('div', { class: 'aside', style: { 'max-width': 'none' } },
      h('b', null, `${count(mass.reduce((n, m) => n + m.songs, 0), 'song')} left out: `),
      ...joined(mass.map(m => `${N(m.songs)} were added on ${dateOnly(m.date)}`)),
      ', all at once, as when a library moves to another computer. When you really found them isn\'t known.'), 4);
    if (songs > 0) page('timeline', 'Discovery timeline', 'cyan', () => {
      const big = finds.reduce((a, b) => b.newSongs > a.newSongs ? b : a);
      return [
        head('Discovery timeline', finds.length > 1 ? `${big.year} was your year for new music` : `The music you found in ${big.year}`,
          'Songs added to your library each year, from the dates iTunes keeps.'),
        columns(finds.map(f => ({
          short: finds.length > 16 ? `'${pad(f.year % 100)}` : String(f.year), value: f.newSongs,
          tip: [h('b', null, count(f.newSongs, 'new song')), h('div', null, `${f.year}: ${count(f.newArtists, 'new artist')}`),
            f.bestSong && h('div', { class: 'k' }, `Played most since: ${f.bestSong.title} · ${f.bestSong.subtitle}`)],
        })), { minTop: 4 }),
        h('div', { class: 'figs', style: { 'margin-top': '16px' } },
          fig(N(songs), songs === 1 ? 'song found' : 'songs found', 1),
          fig(N(artists), artists === 1 ? 'artist found' : 'artists found', 2),
          fig(String(big.year), `${count(big.newSongs, 'song')}, ${count(big.newArtists, 'new artist')}`, 3)),
        massNote,
      ];
    });

    const best = finds.filter(f => f.bestSong);
    if (best.length) page('finds', 'Best find of each year', 'green', () => [
      head('Best find of each year', best.length === 1 ? `Your best find of ${best[0].year}` : 'The keepers', 'From the songs you added each year, the one you\'ve played most since.'),
      yearTiles(best, f => [f.bestSong.title, f.bestSong.subtitle, count(f.bestSong.plays, 'play')]),
    ]);

    const met = finds.filter(f => f.topArtists.length);
    if (met.length) page('found-artists', 'The artists you found', 'amber', () => [
      head('The artists you found', 'When you met them', 'The new artists of each year you\'ve played most since. An artist is new with their first song in your library.'),
      yearTiles(met, f => [f.topArtists[0], f.topArtists.slice(1, 3).join(', '), count(f.newArtists, 'new artist')]),
    ]);

    page('summary', 'All time', 'hero', () => [
      rise(h('p', { class: 'kicker' }, 'All time'), 0),
      rise(h('h2', null, `That's everything so far${r.profile ? `, ${r.profile}` : ''}`), 1),
      h('div', { class: 'figs', style: { 'margin-top': '18px' } },
        fig(N(t.minutes), 'minutes', 2), fig(N(t.plays), 'plays', 3), fig(N(t.songs), 'songs', 4), fig(N(t.artists), 'artists', 5)),
      rise(topFives(r), 6),
      h('div', { class: 'notes' },
        (r.notes || []).map(n => h('p', null, n)),
        h('p', null, `Made with Rewound on ${dateTime(r.generatedAt)} from your snapshots up to ${date(r.upTo)}.`)),
    ]);

    return out;
  }

  // ------------------------------------------------------------------ building blocks

  // The top five songs and artists, next to each other.
  function topFives(r) {
    return h('div', { class: 'sum' },
      h('div', null, h('h3', null, 'Top songs'), h('ol', null, r.topSongs.slice(0, 5).map(s =>
        h('li', { title: `${s.title} · ${s.subtitle}` }, h('b', null, String(s.rank)), s.title, h('span', null, ` · ${s.subtitle}`))))),
      h('div', null, h('h3', null, 'Top artists'), h('ol', null, r.topArtists.slice(0, 5).map(s =>
        h('li', { title: s.title }, h('b', null, String(s.rank)), s.title)))));
  }

  // A tile per year, newest first: its title, the line under it and a small one.
  function yearTiles(years, lines) {
    return h('div', { class: 'tiles' }, [...years].reverse().map((f, k) => {
      const [title, sub, small] = lines(f);
      return rise(h('div', { class: 'tile', title: sub ? `${title} · ${sub}` : title },
        h('div', { class: 'mo' }, String(f.year)), h('div', { class: 't' }, title), h('div', { class: 's' }, sub || '\u00a0'), h('div', { class: 'fine' }, small)), k + 1);
    }));
  }

  function head(kicker, title, sub) {
    return h('div', { class: 'head' },
      rise(h('p', { class: 'kicker' }, kicker), 0),
      rise(h('h2', null, title), 1),
      sub && rise(h('p', { class: 'lede' }, sub), 2));
  }

  function fig(value, label, d) {
    return rise(h('div', { class: 'fig' }, h('b', null, value), h('span', null, label)), d);
  }

  function change(i) {
    if (i.isNew) return h('span', { class: 'chg new', title: 'Not in last year\'s top 50' }, 'NEW');
    if (i.previousRank == null) return null;
    if (i.previousRank === i.rank) return h('span', { class: 'chg same', title: `#${i.previousRank} last year too` }, '=');
    return i.previousRank > i.rank
      ? h('span', { class: 'chg up', title: `#${i.previousRank} last year` }, `▲${i.previousRank - i.rank}`)
      : h('span', { class: 'chg down', title: `#${i.previousRank} last year` }, `▼${i.rank - i.previousRank}`);
  }

  // A ranked list: two columns of five on a wide page. "lead" makes #1 a big row across the top.
  // Items may bring their own number and unit; otherwise plays and minutes.
  function list(items, o) {
    if (!items.length) return null;
    const max = Math.max(...items.map(i => i.plays), 0.0001);
    const num = i => i.number != null
      ? h('div', { class: 'n' }, h('b', null, i.number), h('span', null, i.unit))
      : h('div', { class: 'n' }, h('b', null, N(i.plays)), h('span', null, `${i.plays === 1 ? 'play' : 'plays'} · ${N(i.minutes)} min`));
    const body = (i, lead) => h('div', { style: { 'min-width': '0' } },
      h('div', { class: 't', title: i.title }, i.title, o.compare && change(i)),
      h('div', { class: 's', title: i.subtitle }, i.subtitle),
      !lead && h('div', { class: 'bar', style: { width: `${Math.max(3, i.plays / max * 100)}%` } }));

    const rest = o.lead ? items.slice(1) : items;
    const parts = [];
    if (o.lead) parts.push(rise(h('div', { class: 'lead' }, h('div', { class: 'rk' }, String(items[0].rank)), body(items[0], true), num(items[0])), 3));
    if (rest.length) {
      const two = !o.one && rest.length > 5;
      const rows = two ? Math.ceil(rest.length / 2) : rest.length;
      const ol = h('ol', { class: `list${two ? ' two' : ''}`, style: two ? { 'grid-template-rows': `repeat(${rows}, auto)` } : null },
        rest.map((i, k) => rise(h('li', { class: `row${k === 0 || (two && k === rows) ? ' first' : ''}` },
          h('div', { class: 'rk' }, String(i.rank)), body(i, false), num(i)), 3 + (two ? k % rows : k))));
      parts.push(ol);
    }
    return parts;
  }

  // A column chart: one series, so no legend; the title says what it is. Bars are capped at 24 px, rounded at the
  // top, square at the baseline. The tallest column carries its value; the rest are on hover and keyboard focus.
  function columns(items, o = {}) {
    const max = Math.max(o.minTop || 0, ...items.map(i => i.value));
    const step = niceStep(max / 4);
    const top = Math.max(step, Math.ceil(max / step) * step);
    const ticks = [];
    for (let v = 0; v <= top + step / 2; v += step) ticks.push(v);
    const peak = items.reduce((a, b) => b.value > a.value ? b : a, items[0]);

    const axis = h('div', { class: 'axis' }, ticks.map(v => h('span', { style: { bottom: `${v / top * 100}%` } }, short(v))));
    const cols = h('div', { class: 'cols' },
      ticks.slice(1).map(v => h('div', { class: 'gridline', style: { bottom: `${v / top * 100}%` } })),
      items.map((it, k) => {
        const pct = it.value / top * 100;
        const col = h('div', {
          class: 'col', tabindex: '0', role: 'img',
          'aria-label': it.tip.filter(x => x).map(x => x.textContent).join('. '),
        }, h('i', { class: it.est ? 'est' : '', style: { height: `${pct}%`, '--d': k } }),
        it === peak && it.value > 0 && h('em', { style: { bottom: `calc(${pct}% + 6px)` } }, N(it.value)));
        const tip = e => showTip(it.tip, e && e.clientX != null ? { x: e.clientX, y: e.clientY } : col.getBoundingClientRect());
        col.addEventListener('pointermove', tip);
        col.addEventListener('pointerleave', hideTip);
        col.addEventListener('focus', () => tip(null));
        col.addEventListener('blur', hideTip);
        return col;
      }));
    const months = h('div', { class: 'months' }, items.map(i => h('span', null, i.short)));
    return rise(h('div', { class: 'chart' }, axis, cols, h('div'), months), 3);
  }

  function niceStep(raw) {
    if (raw <= 0) return 1;
    const p = Math.pow(10, Math.floor(Math.log10(raw)));
    for (const m of [1, 2, 2.5, 5, 10]) if (m * p >= raw) return Math.max(1, m * p);
    return 10 * p;
  }
  const short = v => v >= 10000 ? `${nf.format(v / 1000)}K` : nf.format(v);

  // ------------------------------------------------------------------ tooltip

  function showTip(lines, at) {
    const tip = $('tip');
    tip.replaceChildren();
    add(tip, lines);
    tip.hidden = false;
    const w = tip.offsetWidth, ht = tip.offsetHeight;
    let x, y;
    if (at.width != null) { x = at.left + at.width / 2 - w / 2; y = at.top - ht - 8; }
    else { x = at.x + 14; y = at.y - ht - 14; }
    x = Math.max(8, Math.min(window.innerWidth - w - 8, x));
    if (y < 8) y = (at.bottom != null ? at.bottom : at.y) + 14;
    tip.style.left = `${x}px`;
    tip.style.top = `${y}px`;
  }
  function hideTip() { $('tip').hidden = true; }

  // ------------------------------------------------------------------ keys and buttons

  $('prev').addEventListener('click', () => show(index - 1));
  $('next').addEventListener('click', () => show(index + 1));
  document.addEventListener('keydown', e => {
    // The window's page shortcuts (Ctrl+1 to Ctrl+8) work from in here too.
    if (e.ctrlKey && !e.altKey && !e.shiftKey && /^[1-9]$/.test(e.key) && host) {
      e.preventDefault();
      host.postMessage({ type: 'shortcut', key: e.key });
      return;
    }
    if (e.ctrlKey || e.altKey || e.metaKey || !pages.length) return;
    const go = { ArrowRight: index + 1, PageDown: index + 1, ArrowLeft: index - 1, PageUp: index - 1, Home: 0, End: pages.length - 1 }[e.key];
    if (go === undefined) return;
    e.preventDefault();
    show(go);
  });
  document.addEventListener('contextmenu', e => e.preventDefault());

  if (host) {
    host.addEventListener('message', e => handle(e.data));
    host.postMessage({ type: 'ready' });
  } else {
    window.rewind = { handle };   // for a test page in a browser
  }
})();
