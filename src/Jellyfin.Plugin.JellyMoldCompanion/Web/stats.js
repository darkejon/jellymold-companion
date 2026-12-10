/*
  The JellyMold stats page (design §16 idea 12): the app's stats screen on the web, drawn from the plugin's API by the
  viewer's own sign-in. A person sees their own history; an admin can pick anyone the plugin has recorded. The API
  enforces that, not this page.

  Signing in: the page is served from Jellyfin's own address, so where Jellyfin's web client is signed in to this server
  in the same browser, the page uses that sign-in and asks nothing. Otherwise it has its own form, which sends the
  password only to this server, and keeps the sign-in as Jellyfin's web client keeps its own.

  No quizzes: they are not finished in the app yet (2026-11-14).

  Periods, sharing, the calendar and the chart (2026-12-10), as JellyMold's own stats page and watch history have them
  (StatsPeriod.swift, StatsShareCard.swift, HistoryCalendarView.swift, HistoryChartView.swift): this month, this year or
  all time for the whole page; a picture of the figures to share; and the watch history a day at a time.

  The maintainer's words, as the app's (2026-12-10): Show, Season, Episode and Movie — never "series", "programme", "TV"
  or "film" on the page; "show or movie" where it can be either. The API's own names (Series, SeriesRow, Films) and the
  page's ids and anchors stay.
*/
'use strict';

(() => {
  // — Where things are —

  // The page is at <root>/JellyMold/Stats, whatever <root> a base URL or a reverse proxy gives it.
  const ROOT = location.pathname.replace(/\/JellyMold\/Stats\/?$/i, '');
  const at = path => `${ROOT}/${path}`;

  const OWN_SIGN_IN = 'jellymold-stats-sign-in';
  const DEVICE = 'jellymold-stats-device';
  const PERSON = 'jellymold-stats-person';
  const PERIOD = 'jellymold-stats-period';
  const LIST_SHOWN = 5;   // the app's: five of each, and More for the rest

  // Inside Jellyfin's dashboard (its JellyMold Stats item, Configuration/statsMenu.html): drawn in the dashboard's theme,
  // as tall as it is so the dashboard does the scrolling, and opening Jellyfin's pages in the dashboard, not the frame.
  const QUERY = new URLSearchParams(location.search);
  const EMBEDDED = window.parent !== window && QUERY.get('embedded') === 'dashboard';
  const scroller = EMBEDDED ? window.parent : window;
  if (EMBEDDED && ['dark', 'light'].includes(QUERY.get('theme'))) document.documentElement.dataset.theme = QUERY.get('theme');
  if (EMBEDDED) {
    document.documentElement.classList.add('embedded');
    const tell = () => window.parent.postMessage({ jellymoldStats: { height: document.body.offsetHeight } }, location.origin);
    new ResizeObserver(tell).observe(document.body);
  }

  /** Scrolls to y. Inside the dashboard the frame takes its new height first, or the dashboard could not scroll that far. */
  function scrollPage(y) {
    if (EMBEDDED && window.frameElement) window.frameElement.style.height = `${document.body.offsetHeight}px`;
    scroller.scrollTo(0, y);
  }

  const state = {
    server: null,     // System/Info/Public
    token: null,
    own: false,       // signed in on this page, rather than through Jellyfin's web client
    me: null,         // Users/Me
    info: null,       // JellyMold/v1/Info
    people: [],       // for an admin: everyone the plugin has recorded
    person: null,     // whose stats are shown
    period: 'allTime',  // this month, this year (last year, early in January) or all time: the whole page's
    summaries: new Map(), // each period's figures, as fetched
    lists: new Map(), // the full film and series lists, as fetched
    days: null,       // the watch history a day at a time, for the calendar and the chart
    reviews: null,    // the person's own ratings, for the picture to share
    homeScroll: 0,
    zone: (() => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone; } catch { return ''; } })(),
  };

  const main = document.getElementById('main');

  // — Storage, which a private window may refuse —

  function read(store, key) {
    try { return store.getItem(key); } catch { return null; }
  }
  function readJson(store, key) {
    try { return JSON.parse(read(store, key) || 'null'); } catch { return null; }
  }
  function write(store, key, value) {
    try { store.setItem(key, typeof value === 'string' ? value : JSON.stringify(value)); } catch { /* kept for this visit only */ }
  }
  function forget(store, key) {
    try { store.removeItem(key); } catch { /* nothing kept */ }
  }

  // — JellyMold itself: the banner at the top, until it is hidden in this browser —

  const PROMO_HIDDEN = 'jellymold-stats-promo-hidden';
  const promo = document.getElementById('promo');
  promo.hidden = read(localStorage, PROMO_HIDDEN) === '1';
  document.getElementById('promo-hide').addEventListener('click', () => {
    promo.hidden = true;
    write(localStorage, PROMO_HIDDEN, '1');
    document.getElementById('main').focus({ preventScroll: true });
  });

  // — Asking the server —

  function deviceId() {
    let id = read(localStorage, DEVICE);
    if (!id) {
      const bytes = new Uint8Array(16);
      crypto.getRandomValues(bytes);
      id = Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
      write(localStorage, DEVICE, id);
    }
    return id;
  }

  /*
    This page's own sign-in names itself, so it shows as "JellyMold Companion" in Jellyfin's list of devices. With
    Jellyfin's web client's sign-in it sends the token alone: naming itself would rename that device on the server.
  */
  function authorization(token, own) {
    if (token && !own) return `MediaBrowser Token="${token}"`;
    const parts = ['Client="JellyMold Companion"', 'Device="Web browser"', `DeviceId="${deviceId()}"`, 'Version="1"'];
    if (token) parts.push(`Token="${token}"`);
    return `MediaBrowser ${parts.join(', ')}`;
  }

  class Refusal extends Error {
    constructor(status, detail) {
      super(detail || `The server answered ${status}.`);
      this.status = status;
    }
  }

  async function ask(path, { method = 'GET', body, anonymous = false, token = state.token, own = state.own } = {}) {
    const headers = { Accept: 'application/json' };
    if (!anonymous) headers.Authorization = authorization(token, own);
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const response = await fetch(at(path), {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
      credentials: 'omit',
    });
    if (!response.ok) {
      let detail = null;
      try { detail = (await response.json()).Detail; } catch { /* not JSON */ }
      throw new Refusal(response.status, detail);
    }
    return response.status === 204 ? null : response.json();
  }

  const id = value => String(value || '').replace(/-/g, '').toLowerCase();
  /*
    One person at a time (the maintainer's rule, 2026-12-10): every figure, statistics and ratings alike, is the person
    chosen in the bar's picker, never several at once. Each request names its person once, at its start, and nothing is
    drawn for someone who is no longer the one chosen.
  */
  const self = () => state.person === id(state.me.Id);
  const forPerson = (person = state.person) => (person === id(state.me.Id) ? '' : `&userId=${person}`);

  // — Words and numbers, as the app writes them —

  const number = new Intl.NumberFormat();
  const relativeFormat = new Intl.RelativeTimeFormat(undefined, { numeric: 'auto' });

  /** As a headline figure: "412h", "2h 4m", "44m" — hours alone once there are ten of them. */
  function figure(seconds) {
    if (seconds >= 36000) return `${Math.round(seconds / 3600)}h`;
    return written(Math.round(seconds / 60));
  }

  /** As a row gives it: "150h 23m", "2h 25m", "44m" — the minutes kept however many hours. */
  function hoursAndMinutes(seconds) {
    return written(Math.max(1, Math.round(seconds / 60)));
  }

  function written(minutes) {
    const hours = Math.floor(minutes / 60);
    const rest = minutes % 60;
    if (hours === 0) return `${rest}m`;
    return rest === 0 ? `${hours}h` : `${hours}h ${rest}m`;
  }

  function startOfDay(date) {
    return new Date(date.getFullYear(), date.getMonth(), date.getDate());
  }

  /** A date that is one: a tick from another server with no date reads 0001-01-01. */
  const dated = when => (when && new Date(when).getUTCFullYear() > 1900 ? when : null);

  /** Why something has no page here: gone from the library, watched on another server, or only imported. */
  function notHere(item) {
    if (item.RemovedAt) return 'No longer in your library';
    if (item.Origin === 'OtherServer') return 'Watched on another server';
    return 'Not in your library';
  }

  /** "yesterday", "3 days ago", "last week", "2 months ago". */
  function relative(when) {
    const date = new Date(when);
    const now = new Date();
    const days = Math.round((startOfDay(date) - startOfDay(now)) / 86400000);
    if (days === 0) {
      const minutes = Math.round((date - now) / 60000);
      if (Math.abs(minutes) < 1) return relativeFormat.format(0, 'second');
      if (Math.abs(minutes) < 60) return relativeFormat.format(minutes, 'minute');
      return relativeFormat.format(Math.round(minutes / 60), 'hour');
    }
    if (Math.abs(days) < 7) return relativeFormat.format(days, 'day');
    if (Math.abs(days) < 30) return relativeFormat.format(Math.round(days / 7), 'week');
    if (Math.abs(days) < 365) return relativeFormat.format(Math.round(days / 30.44), 'month');
    return relativeFormat.format(Math.round(days / 365.25), 'year');
  }

  const capital = text => text.charAt(0).toLocaleUpperCase() + text.slice(1);

  /** "30 Oct", the year added where it is not this one. */
  function shortDate(date) {
    const options = { day: 'numeric', month: 'short' };
    if (date.getFullYear() !== new Date().getFullYear()) options.year = 'numeric';
    return date.toLocaleDateString(undefined, options);
  }

  /** A date with no time, "2026-03-02", as that day here. */
  function day(text) {
    const [y, m, d] = String(text).split('-').map(Number);
    return new Date(y, m - 1, d);
  }

  const days = count => (count === 1 ? '1 day' : `${number.format(count)} days`);
  const plural = (count, one, many) => (count === 1 ? `1 ${one}` : `${number.format(count)} ${many}`);

  /** "S2 E3 · The Title", or as much of it as the record has. */
  function episodeLine(item) {
    let numbers = '';
    if (item.SeasonNumber != null) numbers += `S${item.SeasonNumber}`;
    if (item.EpisodeNumber != null) numbers += `${numbers ? ' ' : ''}E${item.EpisodeNumber}`;
    return [numbers, item.Name].filter(Boolean).join(' · ');
  }

  // — Periods (2026-12-10): the app's This month, This year and All time, and Last year early in January —

  /*
    The calendar's month and year so far, from midnight here, not the last thirty or 365 days: "December" on a shared
    picture has to mean December. The plugin places each viewing by when it finished, or else was last watched, as the
    app does (StatsPeriod.swift). Last year is offered only from 1 to 14 January, for the year's recap, between This
    year and All time; a remembered Last year after that falls back to This year.
  */
  const PERIODS = { thisMonth: 'This month', thisYear: 'This year', lastYear: 'Last year', allTime: 'All time' };

  function offeredPeriods(now = new Date()) {
    const recap = now.getMonth() === 0 && now.getDate() <= 14;
    return Object.keys(PERIODS).filter(p => p !== 'lastYear' || recap);
  }

  function rememberedPeriod() {
    const kept = read(localStorage, PERIOD);
    if (kept === 'lastYear' && !offeredPeriods().includes('lastYear')) return 'thisYear';
    return Object.hasOwn(PERIODS, kept || '') ? kept : 'allTime';
  }

  /** Where a period begins and ends, at midnight here; null where it is open. */
  function periodRange(period, now = new Date()) {
    const year = now.getFullYear();
    switch (period) {
      case 'thisMonth': return { from: new Date(year, now.getMonth(), 1), to: null };
      case 'thisYear': return { from: new Date(year, 0, 1), to: null };
      case 'lastYear': return { from: new Date(year - 1, 0, 1), to: new Date(year, 0, 1) };
      default: return { from: null, to: null };
    }
  }

  /** The period as the API takes it: nothing for all time. */
  function periodQuery(period) {
    const { from, to } = periodRange(period);
    return (from ? `&from=${encodeURIComponent(from.toISOString())}` : '') + (to ? `&to=${encodeURIComponent(to.toISOString())}` : '');
  }

  /** The period named for a picture looked at later, where "this month" would be wrong by January: "December 2026". */
  function periodLabel(period, now = new Date()) {
    switch (period) {
      case 'thisMonth': return now.toLocaleDateString(undefined, { month: 'long', year: 'numeric' });
      case 'thisYear': return String(now.getFullYear());
      case 'lastYear': return String(now.getFullYear() - 1);
      default: return 'All time';
    }
  }

  /** "this month", "this year", "last year", "yet": a switch with nothing to add says "No movies watched this month". */
  const periodPhrase = period => ({ thisMonth: 'this month', thisYear: 'this year', lastYear: 'last year' })[period] || 'yet';

  /** "No media watched in December so far.", for a period with nothing in it. */
  function nothingWatched(period, now = new Date()) {
    switch (period) {
      case 'thisMonth': return `No media watched in ${now.toLocaleDateString(undefined, { month: 'long' })} so far.`;
      case 'thisYear': return `No media watched in ${now.getFullYear()} so far.`;
      case 'lastYear': return `No media watched in ${now.getFullYear() - 1}.`;
      default: return 'No media watched yet.';
    }
  }

  // — Building the page —

  function h(tag, props, ...children) {
    const node = document.createElement(tag);
    for (const [key, value] of Object.entries(props || {})) {
      if (value == null || value === false) continue;
      if (key === 'class') node.className = value;
      else if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
      else node.setAttribute(key, value === true ? '' : value);
    }
    for (const child of children.flat(Infinity)) {
      if (child == null || child === false) continue;
      node.append(child instanceof Node ? child : String(child));
    }
    return node;
  }

  const ICONS = {
    flame: '<path d="M12 3c.6 3.2 4.8 5.3 4.8 10a4.8 4.8 0 0 1-9.6 0c0-2.3 1.1-3.8 2.3-4.9.3 1.7 1.2 2.7 2.1 3C11.1 8.7 11.3 5.6 12 3z"/>',
    trophy: '<path d="M8 4h8v5.5a4 4 0 0 1-8 0z"/><path d="M8 6H5.2c0 2.3 1.3 3.8 3.1 4.1M16 6h2.8c0 2.3-1.3 3.8-3.1 4.1M12 13.5V17M9 20h6M10 17h4v3h-4z"/>',
    calendar: '<rect x="4" y="5.5" width="16" height="14.5" rx="2"/><path d="M4 10h16M8.5 3.5v4M15.5 3.5v4"/>',
    chevron: '<path d="M1.5 1.5L6.5 7l-5 5.5"/>',
    back: '<path d="M10 2L2.5 10l7.5 8"/>',
    tick: '<circle cx="12" cy="12" r="10" fill="currentColor" stroke="none"/><path d="M7.5 12.3l3 3 6-6.3" stroke="#fff" stroke-width="2.2"/>',
    share: '<path d="M12 3.5v11M8.2 7.2L12 3.5l3.8 3.7"/><path d="M8.8 10.5H7a1.8 1.8 0 0 0-1.8 1.8v6.4A1.8 1.8 0 0 0 7 20.5h10a1.8 1.8 0 0 0 1.8-1.8v-6.4a1.8 1.8 0 0 0-1.8-1.8h-1.8"/>',
    chart: '<path d="M5 20V12M10 20V6M15 20v-9M20 20V9"/>',
    left: '<path d="M14.5 5.5L8 12l6.5 6.5"/>',
    right: '<path d="M9.5 5.5L16 12l-6.5 6.5"/>',
    down: '<path d="M6 9.5l6 6 6-6"/>',
    close: '<path d="M6.5 6.5l11 11M17.5 6.5l-11 11"/>',
  };
  const VIEWBOXES = { chevron: '0 0 8 14', back: '0 0 12 20' };

  function icon(name, className) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', VIEWBOXES[name] || '0 0 24 24');
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '1.8');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    svg.setAttribute('aria-hidden', 'true');
    if (className) svg.setAttribute('class', className);
    svg.innerHTML = ICONS[name];   // the page's own drawings, never data
    return svg;
  }

  /** Jellyfin's own page for an item, in its web client — what a row opens, as the app's rows open the item. */
  function itemPage(itemId) {
    return itemId && state.server ? at(`web/#/details?id=${id(itemId)}&serverId=${encodeURIComponent(state.server.Id)}`) : null;
  }

  function row(href, children) {
    return h('li', null, href ? h('a', { class: 'row', href, target: EMBEDDED ? '_top' : null }, children) : h('div', { class: 'row' }, children));
  }

  function line(first, last, className) {
    return h('div', { class: className ? `line ${className}` : 'line' }, h('span', null, first), last != null && last !== '' ? h('span', null, last) : null);
  }

  function bar(fraction, done) {
    const fill = h('div', { class: done ? 'bar-fill done' : 'bar-fill' });
    fill.style.width = `${Math.round(Math.min(Math.max(fraction, 0), 1) * 1000) / 10}%`;
    return h('div', { class: 'bar-track', 'aria-hidden': 'true' }, fill);
  }

  function stat(symbol, title, detail, value) {
    return h('li', { class: 'with-icon' }, h('div', { class: 'stat' },
      h('span', { class: 'stat-icon' }, icon(symbol)),
      h('span', { class: 'stat-text' }, title, detail ? h('span', { class: 'stat-detail' }, detail) : null),
      h('span', { class: 'stat-value' }, value)));
  }

  function section(className, title, items, foot) {
    return h('section', { class: `section ${className}`, 'aria-label': title },
      h('h2', null, title),
      h('ul', { class: 'list' }, items),
      foot ? h('p', { class: 'section-foot' }, foot) : null);
  }

  /** Three figures across, each centred in its own third: the card's, or a section's time at the head of its list. */
  function figures(list, compact) {
    return h('div', { class: compact ? 'figures compact' : 'figures' }, list.map(f => h('div', { class: 'figure' },
      f.above ? h('span', { class: 'figure-above' }, f.above) : null,
      h('span', { class: 'figure-value' }, f.value),
      h('span', { class: 'figure-label' }, f.below))));
  }

  // — Rows —

  /** A film watched or under way: title and year, a bar for how far into one under way, when, and how long it runs. */
  function filmRow(film) {
    const item = film.Item;
    const runtime = film.RuntimeSeconds;
    const position = film.Finished ? null : film.PositionSeconds;
    let said = null;
    if (!item.InLibrary) said = notHere(item);
    else if (dated(film.LastWatched) && film.Viewings > 1) said = `Watched ${film.Viewings === 2 ? 'twice' : `${number.format(film.Viewings)} times`}, last ${relative(film.LastWatched)}`;
    else if (dated(film.LastWatched)) said = `Last watched ${relative(film.LastWatched)}`;

    let length = null;
    if (position != null && runtime) length = `${hoursAndMinutes(position)} of ${hoursAndMinutes(runtime)}`;
    else if (position != null) length = hoursAndMinutes(position);
    else if (runtime) length = hoursAndMinutes(runtime);

    return row(item.InLibrary ? itemPage(item.Id) : null, [
      line(item.Name, item.ProductionYear != null ? String(item.ProductionYear) : null),
      position != null && runtime ? bar(position / runtime) : null,
      said || length ? line(said || '', length, 'sub') : null,
    ]);
  }

  /** A series started: episodes watched out of its total, a bar for how far, and when it was last watched. */
  function seriesRow(series) {
    const total = series.EpisodesInLibrary;
    const watched = series.EpisodesWatched;
    const count = total != null ? `${number.format(watched)} of ${number.format(total)}` : plural(watched, 'episode', 'episodes');
    const right = h('span', { class: 'count' }, count);
    const top = h('div', { class: 'line' }, h('span', null, series.Name),
      series.Finished ? icon('tick', 'tick') : null,
      series.Finished ? h('span', { class: 'visually-hidden' }, 'Finished') : null,
      right);

    let said = '';
    if (!series.InLibrary) said = series.Origin === 'OtherServer' ? 'Watched on another server' : 'No longer in your library';
    else if (dated(series.LastWatched)) said = `Last watched ${relative(series.LastWatched)}`;

    return row(series.InLibrary ? itemPage(series.SeriesId) : null, [
      top,
      total > 0 ? bar(watched / total, series.Finished) : null,
      said || series.CreditedSeconds > 0 ? line(said, series.CreditedSeconds > 0 ? hoursAndMinutes(series.CreditedSeconds) : null, 'sub') : null,
    ]);
  }

  /** Something watched lately: a film, or an episode under its series. */
  function recentRow(entry) {
    const item = entry.Item;
    const episode = item.Type === 'Episode';
    const sub = episode ? episodeLine(item) : (item.InLibrary ? null : notHere(item));
    const when = dated(entry.LastActivityAt) ? capital(relative(entry.LastActivityAt)) : null;
    return row(item.InLibrary ? itemPage(episode ? item.SeriesId : item.Id) : null, [
      line(episode ? (item.SeriesName || item.Name) : item.Name, when ? h('span', { class: 'when' }, when) : null, null),
      sub ? h('div', { class: 'line sub' }, h('span', null, sub)) : null,
    ]);
  }

  function moreRow(href) {
    return h('li', null, h('a', { class: 'row more', href }, h('span', null, 'More'), icon('chevron')));
  }

  // — Views —

  function show(...nodes) {
    main.replaceChildren(...nodes.filter(Boolean));
  }

  function heading(title, below) {
    return h('div', { class: 'title' }, h('h1', null, title), below ? h('p', null, below) : null);
  }

  function personName() {
    if (self()) return state.me.Name;
    const person = state.people.find(p => id(p.UserId) === state.person);
    return person ? person.Name : 'someone';
  }

  function pageTitle() {
    return self() ? 'Your stats' : `Stats for ${personName()}`;
  }

  function note(lines, action) {
    return h('div', { class: 'card note', role: 'status' }, lines.map(text => h('p', null, text)), action || null);
  }

  function failure(error, retry) {
    const words = error instanceof Refusal
      ? [error.message]
      : ['The server can’t be reached right now.'];
    return note(words, retry ? h('button', { type: 'button', class: 'primary', onclick: retry }, 'Try again') : null);
  }

  function placeholder() {
    return h('section', { class: 'hero placeholder', 'aria-busy': 'true' },
      h('h2', null, cardTitle()),
      h('div', { class: 'rule' }),
      figures([{ value: '–', below: 'Movies' }, { value: '–', below: 'Episodes' }, { value: '–', below: 'Shows finished' }]));
  }

  /** "Watched", or "Watched this month": the app's card title, the period in it. */
  const cardTitle = (period = state.period) => (period === 'allTime' ? 'Watched' : `Watched ${PERIODS[period].toLowerCase()}`);

  const summaryKey = (period = state.period) => `${state.person}|${period}`;

  /** A period's figures, fetched once a visit for each person. */
  async function summaryFor(period) {
    const person = state.person;
    const key = `${person}|${period}`;
    if (!state.summaries.has(key)) {
      state.summaries.set(key, await ask(`JellyMold/v1/Summary?recent=${LIST_SHOWN}&tz=${encodeURIComponent(state.zone)}${periodQuery(period)}${forPerson(person)}`));
    }
    return state.summaries.get(key);
  }

  async function home() {
    document.title = 'JellyMold stats';
    const top = heading(pageTitle(), state.server ? `On ${state.server.ServerName}` : null);
    const period = state.period;
    const person = state.person;
    let summary = state.summaries.get(summaryKey(period));
    if (!summary) {
      show(top, periodRow(), placeholder());
      try {
        summary = await summaryFor(period);
      } catch (error) {
        if (error instanceof Refusal && error.status === 401) return signedOut();
        if (route() !== 'home' || state.person !== person) return;
        show(top, periodRow(), failure(error, () => home()));
        return;
      }
    }
    if (route() !== 'home' || state.period !== period || state.person !== person) return;   // moved on while it loaded
    show(top, periodRow(), ...watched(summary));
    scrollPage(state.homeScroll);
  }

  /**
    The period, for the whole page, and Share beside it (the app's row under its title, 2026-12-03). The app's segmented
    control, built from radio buttons so the arrow keys move along it.
  */
  function periodRow() {
    return h('div', { class: 'period-row' }, periodControl(state.period, choosePeriod),
      h('button', { type: 'button', class: 'share-button', onclick: () => openStatsShare() }, icon('share'), h('span', null, 'Share')));
  }

  let controlCount = 0;
  function segmented(label, options, chosen, choose) {
    const name = `segmented-${++controlCount}`;
    return h('fieldset', { class: 'segmented' },
      h('legend', { class: 'visually-hidden' }, label),
      options.map(([value, words]) => h('label', null,
        h('input', { type: 'radio', name, value, checked: value === chosen, onchange: () => choose(value) }),
        h('span', null, words))));
  }

  const periodControl = (chosen, choose) => segmented('Period', offeredPeriods().map(p => [p, PERIODS[p]]), chosen, choose);

  function choosePeriod(period) {
    if (period === state.period || !Object.hasOwn(PERIODS, period)) return;
    state.period = period;
    write(localStorage, PERIOD, period);
    if (route() === 'home') {
      state.homeScroll = scroller.scrollY;
      home();
    }
  }

  /** The watching half of the app's page: the card, then each section the history has something for. */
  function watched(summary) {
    const parts = [];
    const period = state.period;
    if (self() && state.info && state.info.You && state.info.You.Recorded === false) {
      parts.push(note([
        'Your history isn’t being recorded on this server.',
        state.info.You.IsAdmin
          ? 'Turn it on in JellyMold Companion’s settings, under Who to record.'
          : 'An administrator can turn it on in JellyMold Companion’s settings.',
      ]));
    }

    const films = summary.Films;
    const episodes = summary.Episodes;
    const series = summary.Series;
    const anything = films.Watched + films.UnderWay + episodes.Watched + series.Started > 0;

    // The card: films and episodes watched to the end, series finished; beneath, the time. A month or a year with
    // nothing in it still shows its noughts, as the app's does; only an empty history says so instead.
    const card = [h('h2', null, cardTitle(period)), h('div', { class: 'rule' })];
    if (!anything && period === 'allTime') {
      card.push(h('p', { class: 'hero-message' }, self()
        ? 'Watch something, and your stats will show up here.'
        : 'Nothing watched here yet.'));
    } else {
      card.push(figures([
        { value: number.format(films.Watched), below: 'Movies' },
        { value: number.format(episodes.Watched), below: 'Episodes' },
        { value: number.format(series.Finished), below: 'Shows finished' },
      ]));
      const total = films.CreditedSeconds + episodes.CreditedSeconds;
      const spent = films.ActualSeconds + episodes.ActualSeconds;
      if (total > 0 || spent > 0) {
        card.push(h('div', { class: 'rule' }));
        if (total > 0) card.push(h('p', { class: 'total' }, 'Total watch time: ', h('strong', null, figure(total))));
        if (spent > 0) {
          const since = recordingSince(period);
          card.push(h('p', { class: 'spent' },
            since ? `Time spent watching since ${shortDate(since)}: ` : 'Time spent watching: ',
            h('strong', null, figure(spent))));
        }
      }
    }
    parts.push(h('section', { class: 'hero', 'aria-label': cardTitle(period) }, card));
    if (!anything && period === 'allTime') return parts;

    const left = [];
    const right = [];

    // Days in a row with something watched, now and at best.
    const streaks = summary.Streaks;
    if (streaks && streaks.LongestDays > 0) {
      const from = streaks.LongestFrom ? day(streaks.LongestFrom) : null;
      const to = streaks.LongestTo ? day(streaks.LongestTo) : null;
      const dates = from && to && from.getTime() !== to.getTime() ? `${shortDate(from)} to ${shortDate(to)}` : null;
      right.push(section('s-streaks', 'Watching streaks', [
        stat('flame', 'Current streak', null, days(streaks.CurrentDays)),
        stat('trophy', 'Longest streak', dates, days(streaks.LongestDays)),
      ]));
    }

    // Movies: the time, the latest five, and More.
    if (films.Recent.length) {
      const items = [];
      if (films.CreditedSeconds > 0 && films.AverageRuntimeSeconds && films.Longest && films.Longest.RuntimeSeconds) {
        items.push(h('li', null, figures([
          { above: 'Total', value: figure(films.CreditedSeconds), below: 'Watch time' },
          { above: 'Average', value: figure(films.AverageRuntimeSeconds), below: 'Movie duration' },
          { above: 'Longest', value: figure(films.Longest.RuntimeSeconds), below: films.Longest.Item.Name },
        ], true)));
      }
      items.push(...films.Recent.map(filmRow));
      if (films.Watched + films.UnderWay > LIST_SHOWN) items.push(moreRow('#films'));
      left.push(section('s-films', 'Movies', items));
    }

    // Shows: the time, the latest five, and More.
    if (series.Recent.length) {
      const items = [];
      if (episodes.CreditedSeconds > 0 && episodes.AverageRuntimeSeconds && series.MostWatched) {
        items.push(h('li', null, figures([
          { above: 'Total', value: figure(episodes.CreditedSeconds), below: 'Watch time' },
          { above: 'Average', value: figure(episodes.AverageRuntimeSeconds), below: 'Episode duration' },
          { above: 'Most watched', value: figure(series.MostWatched.CreditedSeconds), below: series.MostWatched.Name },
        ], true)));
      }
      items.push(...series.Recent.map(seriesRow));
      if (series.Started > LIST_SHOWN) items.push(moreRow('#shows'));
      left.push(section('s-series', 'Shows', items));
    }

    // The five most recently watched in the period, and the whole history a tap away (the app's, 2026-12-08): a line
    // saying so where the period has none, and the link still.
    const seen = new Set();
    const recent = (summary.Recent || []).filter(entry => {
      const key = id(entry.Item.Id);
      if (seen.has(key)) return false;
      seen.add(key);
      return true;
    }).slice(0, LIST_SHOWN);
    const historyLink = h('li', null, h('a', { class: 'row more accent', href: '#history' }, h('span', null, 'Full watch history'), icon('chevron')));
    right.push(section('s-recent', 'Recently watched', [
      ...(recent.length ? recent.map(recentRow) : [h('li', null, h('div', { class: 'row muted' }, nothingWatched(period)))]),
      historyLink,
    ]));

    // Each year's watching, the latest first. One year is no comparison, so the section waits for a second.
    const years = (summary.ByYear || []).filter(y => y.Viewings > 0).sort((a, b) => b.Year - a.Year);
    if (years.length > 1) {
      right.push(section('s-years', 'By year', years.map(y => stat('calendar', String(y.Year),
        y.Viewings === 1 ? '1 movie or episode watched' : `${number.format(y.Viewings)} movies and episodes watched`,
        figure(y.CreditedSeconds)))));
    }

    parts.push(h('div', { class: 'columns' }, h('div', { class: 'column' }, left), h('div', { class: 'column' }, right)));
    return parts;
  }

  /**
    When recording began, for "Time spent watching since…". In a month or a year the time is the period's, so it is said
    only where recording began part way through it: "since 6 Nov" under December's figure would read as November's too.
  */
  function recordingSince(period = 'allTime') {
    let since = null;
    if (self()) since = state.info && state.info.You && state.info.You.RecordingSince;
    else {
      const person = state.people.find(p => id(p.UserId) === state.person);
      since = person && person.RecordingSince;
    }
    if (!since) return null;
    const began = new Date(since);
    const { from } = periodRange(period);
    return from && began <= from ? null : began;
  }

  const ORDERS = {
    films: [
      ['recent', 'Most recent', n => `${plural(n, 'movie', 'movies')}, most recently watched first`],
      ['title', 'A to Z', n => `${plural(n, 'movie', 'movies')}, A to Z`],
    ],
    series: [
      ['recent', 'Most recent', n => `${plural(n, 'show', 'shows')}, most recently watched first`],
      ['mostWatched', 'Most episodes watched', n => `${plural(n, 'show', 'shows')}, most episodes watched first`],
      ['mostComplete', 'Most complete', n => `${plural(n, 'show', 'shows')}, finished first, then by how far through`],
      ['title', 'A to Z', n => `${plural(n, 'show', 'shows')}, A to Z`],
    ],
  };
  const chosenOrder = { films: 'recent', series: 'recent' };

  /** Every film, or every series, on a page of its own, in the order chosen. */
  async function everything(kind) {
    const title = kind === 'films' ? 'Movies' : 'Shows';
    document.title = `${title} · JellyMold stats`;
    const back = backLink();
    // The page's period, named: "December 2026", with whose they are for someone else's.
    const period = state.period;
    const below = [self() ? null : personName(), period === 'allTime' ? null : periodLabel(period)].filter(Boolean).join(' · ');
    const top = heading(title, below || null);
    show(back, top, h('p', { class: 'loading' }, 'Loading…'));
    scrollPage(0);

    const order = chosenOrder[kind];
    const person = state.person;
    let rows;
    try {
      rows = await allRows(kind, order, period);
    } catch (error) {
      if (error instanceof Refusal && error.status === 401) return signedOut();
      if (route() !== kind || state.person !== person) return;
      show(back, top, failure(error, () => everything(kind)));
      return;
    }
    if (route() !== kind || chosenOrder[kind] !== order || state.period !== period || state.person !== person) return;

    const choices = ORDERS[kind];
    const describe = choices.find(c => c[0] === order)[2];
    const select = h('select', {
      onchange: event => { chosenOrder[kind] = event.target.value; everything(kind); },
    }, choices.map(([value, label]) => h('option', { value, selected: value === order }, label)));

    show(back, top, h('section', { class: `section` },
      h('div', { class: 'list-head' },
        h('h2', null, describe(rows.length)),
        h('label', { class: 'order' }, h('span', null, 'Order'), select)),
      h('ul', { class: 'list' }, rows.map(kind === 'films' ? filmRow : seriesRow))));
  }

  async function allRows(kind, order, period = 'allTime') {
    const person = state.person;
    const key = `${person}|${kind}|${order}|${period}`;
    if (state.lists.has(key)) return state.lists.get(key);
    const endpoint = kind === 'films' ? 'Films' : 'Series';
    const rows = [];
    for (;;) {
      const page = await ask(`JellyMold/v1/${endpoint}?order=${order}&startIndex=${rows.length}&limit=500${periodQuery(period)}${forPerson(person)}`);
      rows.push(...page.Items);
      if (!page.Items.length || rows.length >= page.TotalRecordCount) break;
    }
    state.lists.set(key, rows);
    return rows;
  }

  // — Dialogs: the share sheet, and a day's list —

  /**
    A dialog over the page, closed by its button, Escape, or a click outside it. Inside the dashboard the page is as tall
    as itself and the dashboard does the scrolling, so a dialog centred in the frame could sit out of sight: there it is
    placed where the dashboard is showing.
  */
  function openDialog(className, label, body) {
    const close = h('button', { type: 'button', class: 'sheet-close', 'aria-label': 'Close' }, icon('close'));
    const dialog = h('dialog', { class: `sheet ${className}`, 'aria-label': label }, h('div', { class: 'sheet-body' }, close, body));
    close.addEventListener('click', () => dialog.close());
    dialog.addEventListener('click', event => { if (event.target === dialog) dialog.close(); });
    dialog.addEventListener('close', () => dialog.remove());
    document.body.append(dialog);
    if (EMBEDDED && window.frameElement) {
      // Below the dashboard's own bar, which lies over the top of the frame once the dashboard has scrolled.
      const frame = window.frameElement.getBoundingClientRect();
      const top = Math.max(16, dashboardBar() + 12 - frame.top);
      const bottom = Math.min(window.parent.innerHeight, frame.bottom) - frame.top - 16;
      dialog.classList.add('placed');
      dialog.style.top = `${top}px`;
      dialog.style.maxHeight = `${Math.max(280, bottom - top)}px`;
    }
    dialog.showModal();
    return dialog;
  }

  /**
    Where the dashboard's bar ends, in its window: the lowest of Jellyfin's fixed bars (10.10's skinHeader, 12's app bar),
    or room for one where none can be found.
  */
  function dashboardBar() {
    try {
      const bottoms = [...window.parent.document.querySelectorAll('.skinHeader, .MuiAppBar-root, header')]
        .filter(bar => ['fixed', 'sticky'].includes(window.parent.getComputedStyle(bar).position))
        .map(bar => bar.getBoundingClientRect().bottom)
        .filter(bottom => bottom > 0 && bottom < 200);
      if (bottoms.length) return Math.max(...bottoms);
    } catch { /* not this page's to read */ }
    return 64;
  }

  // — Sharing a picture —

  const canvasBlob = canvas => new Promise((resolve, reject) =>
    canvas.toBlob(blob => (blob ? resolve(blob) : reject(new Error('No picture'))), 'image/png'));

  /**
    How a picture leaves the page: the system's share sheet where the browser has one (Safari, and Edge or Chrome on most
    computers and phones), copying it, and saving it. The first two need a secure address — https, or this computer's
    own — so on a server reached by plain http, saving is offered alone. The buttons wait while a picture is being made.
  */
  function shareActions(status) {
    let picture = null;
    const say = words => { status.textContent = words; };
    const buttons = [];
    const probe = typeof File === 'function' ? new File([new Blob()], 'probe.png', { type: 'image/png' }) : null;
    if (probe && navigator.canShare && navigator.canShare({ files: [probe] })) {
      buttons.push(h('button', { type: 'button', class: 'primary', onclick: async () => {
        if (!picture) return;
        say('');
        try {
          const shared = { files: [new File([picture.blob], picture.name, { type: 'image/png' })] };
          if (picture.text) shared.text = picture.text;
          await navigator.share(shared);
        } catch (error) {
          if (error.name !== 'AbortError') say('It couldn’t be shared from this browser. Save the image instead.');
        }
      } }, icon('share'), h('span', null, 'Share')));
    }
    if (navigator.clipboard && navigator.clipboard.write && window.ClipboardItem) {
      buttons.push(h('button', { type: 'button', class: 'secondary', onclick: async () => {
        if (!picture) return;
        try {
          await navigator.clipboard.write([new window.ClipboardItem({ 'image/png': picture.blob })]);
          say('Copied.');
        } catch {
          say('It couldn’t be copied from this browser. Save the image instead.');
        }
      } }, 'Copy image'));
    }
    buttons.push(h('button', { type: 'button', class: buttons.length ? 'secondary' : 'primary', onclick: () => {
      if (!picture) return;
      const url = URL.createObjectURL(picture.blob);
      const link = h('a', { href: url, download: picture.name });
      document.body.append(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 30000);
    } }, 'Save image'));
    const node = h('div', { class: 'share-actions' }, buttons);
    const ready = made => {
      picture = made;
      for (const button of buttons) button.disabled = !made;
    };
    ready(null);
    return { node, ready };
  }

  /** The share sheet for a picture made once: the calendar's or the chart's. */
  async function openPictureShare(make) {
    const preview = h('div', { class: 'share-preview' }, h('p', { class: 'loading' }, 'Making the picture…'));
    const status = h('p', { class: 'share-status', role: 'status' });
    const actions = shareActions(status);
    openDialog('share-sheet', 'Share', [h('h2', null, 'Share'), preview, actions.node, status]);
    try {
      const made = await make();
      preview.replaceChildren(made.canvas);
      actions.ready({ blob: await canvasBlob(made.canvas), name: made.name, text: made.text });
    } catch {
      preview.replaceChildren(h('p', { class: 'share-status' }, 'The picture couldn’t be made.'));
    }
  }

  // — The stats card to share (StatsShareCard.swift, 2026-12-03 and 2026-12-10) —

  /*
    What can be added beside the headline figures, each a switch on the share sheet, remembered: ratings, top series,
    latest films, streaks, in the app's order. The app's quizzes are left out: the web page has none. A switch with nothing
    to add is greyed out with the reason. Until the viewer changes one: ratings, series and films on, streaks off.
  */
  const CARD_SECTIONS = ['ratings', 'series', 'films', 'streaks'];
  const CARD_CHOICES = 'jellymold-stats-card';
  const LISTED = 3;

  function cardChoices() {
    const kept = read(localStorage, CARD_CHOICES);
    return new Set((kept == null ? 'ratings,series,films' : kept).split(',').filter(Boolean));
  }

  async function openStatsShare() {
    let period = state.period;
    const periodHolder = h('div', { class: 'share-period' });
    const preview = h('div', { class: 'share-preview' });
    const switches = h('div', { class: 'share-switches' });
    const status = h('p', { class: 'share-status', role: 'status' });
    const actions = shareActions(status);
    openDialog('share-sheet', 'Share your stats', [h('h2', null, 'Share'), periodHolder, preview, switches, actions.node, status]);

    let drawing = 0;
    async function draw() {
      const ticket = ++drawing;
      actions.ready(null);
      status.textContent = '';
      // The page's own period: choosing one here changes the page beneath too, so the two never disagree.
      periodHolder.replaceChildren(periodControl(period, chosen => {
        period = chosen;
        choosePeriod(chosen);
        draw();
      }));
      if (!preview.firstChild || preview.querySelector('.loading')) preview.replaceChildren(h('p', { class: 'loading' }, 'Loading…'));
      else preview.classList.add('busy');
      let content;
      try {
        content = await cardContent(period);
      } catch (error) {
        if (ticket !== drawing) return;
        if (error instanceof Refusal && error.status === 401) return signedOut();
        preview.classList.remove('busy');
        preview.replaceChildren(failure(error, draw));
        return;
      }
      if (ticket !== drawing) return;
      const chosen = cardChoices();
      switches.replaceChildren(...CARD_SECTIONS.map(section => {
        const reason = content.reason(section);
        const name = section === 'films' && chosen.has('ratings') && content.topFilmsByRating.some(l => l.halfStars != null)
          ? 'Top movies' : { ratings: 'Ratings', series: 'Top shows', films: 'Latest movies', streaks: 'Streaks' }[section];
        const box = h('input', { type: 'checkbox', checked: chosen.has(section) && !reason, disabled: Boolean(reason), onchange: event => {
          const now = cardChoices();
          if (event.target.checked) now.add(section); else now.delete(section);
          write(localStorage, CARD_CHOICES, CARD_SECTIONS.filter(s => now.has(s)).join(','));
          draw();
        } });
        return h('label', { class: reason ? 'switch off' : 'switch' }, box,
          h('span', { class: 'switch-text' }, name, reason ? h('span', { class: 'switch-reason' }, reason) : null));
      }));
      const canvas = await drawStatsCard(content, chosen);
      if (ticket !== drawing) return;
      preview.classList.remove('busy');
      preview.replaceChildren(canvas);
      const blob = await canvasBlob(canvas);
      if (ticket === drawing) actions.ready({ blob, name: `JellyMold ${content.label}.png`, text: content.shareLine });
    }
    draw();
  }

  // Ratings beside what was watched: only ratings the viewer gave, never one worked out for them (the app's rule,
  // 2026-12-10).

  const folded = text => String(text || '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLocaleLowerCase();
  const RATED_KINDS = { Movie: 'film', Series: 'show', Season: 'season', Episode: 'episode' };
  /** Best first: the most stars, then the more recently rated. */
  const higher = (a, b) => b.halfStars - a.halfStars || b.ratedAt - a.ratedAt;

  /** Every rating the person has given here, from the reviews feed; none where the server keeps none. */
  async function allReviews() {
    if (state.reviews && state.reviews.person === state.person) return state.reviews.list;
    const person = state.person;
    const latest = new Map();
    try {
      let since = null;
      for (;;) {
        const feed = await ask(`JellyMold/v1/Reviews?limit=500${since ? `&since=${encodeURIComponent(since)}` : ''}${forPerson(person)}`);
        for (const review of feed.Changed || []) latest.set(id(review.ItemId), review);
        since = feed.Next;
        if (!feed.More || !since) break;
      }
    } catch (error) {
      if (!(error instanceof Refusal) || error.status === 401) throw error;
    }
    const list = [...latest.values()]
      .filter(r => !r.Deleted && r.Rating > 0 && r.Item && RATED_KINDS[r.Item.Type])
      .map(r => ({
        kind: RATED_KINDS[r.Item.Type],
        title: r.Item.Name || '',
        seriesName: r.Item.SeriesName || null,
        seasonNumber: r.Item.SeasonNumber,
        episodeNumber: r.Item.EpisodeNumber,
        year: r.Item.ProductionYear,
        halfStars: r.Rating,
        ratedAt: new Date(r.RatedAt),
      }));
    if (state.person === person) state.reviews = { person, list };
    return list;
  }

  /** What a show's stars can be, best first: the show's own rating; else its seasons'; and only else its episodes'. */
  function seriesPicks(name, ratings) {
    const wanted = folded(name);
    const show = ratings.filter(r => r.kind === 'show' && folded(r.title) === wanted).sort(higher).slice(0, 1);
    const seasons = ratings.filter(r => r.kind === 'season' && folded(r.seriesName) === wanted).sort(higher);
    if (show.length || seasons.length) return [...show, ...seasons];
    return ratings.filter(r => r.kind === 'episode' && folded(r.seriesName) === wanted).sort(higher);
  }

  /** "Season 2", "F Sharp · S1 E2"; nothing for the whole show. */
  function ratedPart(rating) {
    if (rating.kind === 'season') return rating.title || (rating.seasonNumber != null ? `Season ${rating.seasonNumber}` : null);
    if (rating.kind !== 'episode') return null;
    const found = [];
    if (rating.seriesName && rating.title) found.push(rating.title);
    if (rating.seasonNumber != null && rating.episodeNumber != null) found.push(`S${rating.seasonNumber} E${rating.episodeNumber}`);
    return found.length ? found.join(' · ') : null;
  }

  const withRating = (line, rating) => ({ ...line, halfStars: rating.halfStars, part: ratedPart(rating) });

  /**
    Top shows by stars, a different show in each row where there are enough of them: each show's best pick, the most
    stars first; then, where that leaves room, the shows' further picks; then shows watched but not rated, by watch time.
  */
  function rankedSeries(series, ratings) {
    const picks = series.map(line => seriesPicks(line.name, ratings).map(r => withRating(line, r)));
    const byStars = (a, b) => (b.line.halfStars || 0) - (a.line.halfStars || 0) || a.offset - b.offset;
    let chosen = picks.flatMap((own, offset) => (own.length ? [{ offset, line: own[0] }] : [])).sort(byStars).slice(0, LISTED);
    if (chosen.length < LISTED) {
      const more = picks.flatMap((own, offset) => own.slice(1).map(line => ({ offset, line })));
      chosen = chosen.concat(more.sort(byStars).slice(0, LISTED - chosen.length));
    }
    return [...chosen.map(c => c.line), ...series.filter((_, i) => !picks[i].length)].slice(0, LISTED);
  }

  /** The rated first, most stars first, then the unrated in the order given: three. */
  function rankedByStars(lines) {
    const rated = lines.map((line, offset) => ({ line, offset })).filter(x => x.line.halfStars != null)
      .sort((a, b) => b.line.halfStars - a.line.halfStars || a.offset - b.offset).map(x => x.line);
    return [...rated, ...lines.filter(l => l.halfStars == null)].slice(0, LISTED);
  }

  /** A film's rating, by its name and, where both know it, its year. */
  function filmRating(name, year, ratings) {
    const wanted = folded(name);
    const found = ratings.find(r => r.kind === 'film' && folded(r.title) === wanted && (year == null || r.year == null || r.year === year));
    return found ? found.halfStars : null;
  }

  /** The period's best-rated show, each show by its best pick, naming what was rated: "Yellowjackets, Season 2". */
  function topRatedSeries(ratings) {
    const names = new Map();
    for (const r of ratings) {
      if (r.kind === 'film') continue;
      const name = r.kind === 'show' ? r.title : (r.seriesName || '');
      if (name) names.set(folded(name), name);
    }
    let best = null;
    for (const name of names.values()) {
      const pick = seriesPicks(name, ratings)[0];
      if (pick && (!best || higher(pick, best.pick) < 0)) best = { name, pick };
    }
    return best ? { ...withRating({ name: best.name, detail: '' }, best.pick), top: true } : null;
  }

  /** A list with the period's best crowned where it holds it (the same show and the same part), and the best where not. */
  function crowned(lines, best) {
    if (!best) return { lines, elsewhere: null };
    const index = lines.findIndex(l => folded(l.name) === folded(best.name) && (l.part || null) === (best.part || null));
    if (index < 0) return { lines, elsewhere: best };
    return { lines: lines.map((l, i) => (i === index ? { ...l, top: true } : l)), elsewhere: null };
  }

  /** Everything the card can show for a period, from the page's own figures and the person's ratings. */
  async function cardContent(period) {
    const [summary, films, series, every] = await Promise.all([
      summaryFor(period), allRows('films', 'recent', period), allRows('series', 'recent', period), allReviews(),
    ]);
    const now = new Date();
    const { from, to } = periodRange(period, now);
    const ratings = every.filter(r => (!from || r.ratedAt >= from) && (!to || r.ratedAt < to));
    const allSeries = series.filter(s => s.CreditedSeconds > 0).sort((a, b) => b.CreditedSeconds - a.CreditedSeconds)
      .map(s => ({ name: s.Name, detail: figure(s.CreditedSeconds) }));
    const allFilms = films.filter(f => f.Finished).map(f => ({
      name: f.Item.Name,
      detail: f.Item.ProductionYear != null ? String(f.Item.ProductionYear) : '',
      halfStars: filmRating(f.Item.Name, f.Item.ProductionYear, every),
    }));
    const topSeries = allSeries.slice(0, LISTED).map(line => {
      const pick = seriesPicks(line.name, every)[0];
      return pick ? withRating(line, pick) : line;
    });
    const latestFilms = allFilms.slice(0, LISTED);
    const bestFilm = ratings.filter(r => r.kind === 'film').sort(higher)[0];
    const watchTime = summary.Films.CreditedSeconds + summary.Episodes.CreditedSeconds;
    const label = periodLabel(period, now);
    const phrase = periodPhrase(period);
    const average = ratings.length
      ? { count: ratings.length, halfStars: Math.round(ratings.reduce((t, r) => t + r.halfStars, 0) / ratings.length) }
      : null;
    const streak = summary.Streaks && summary.Streaks.LongestDays > 0
      ? { current: summary.Streaks.CurrentDays, longest: summary.Streaks.LongestDays }
      : null;
    const counted = (value, one, many) => ({ value: number.format(value), label: value === 1 ? one : many });
    return {
      label,
      // Named rather than relative: a shared picture is looked at later, when "this month" is wrong.
      title: period === 'allTime' ? 'Watched, all time' : `Watched in ${label}`,
      figures: [
        counted(summary.Films.Watched, 'Movie', 'Movies'),
        counted(summary.Episodes.Watched, 'Episode', 'Episodes'),
        counted(summary.Series.Finished, 'Shows finished', 'Shows finished'),
      ],
      watchTime,
      average,
      streak,
      topSeries,
      latestFilms,
      topSeriesByRating: rankedSeries(allSeries, every),
      topFilmsByRating: rankedByStars(allFilms),
      bestSeries: topRatedSeries(ratings),
      bestFilm: bestFilm ? { name: bestFilm.title, detail: '', halfStars: bestFilm.halfStars, top: true } : null,
      shareLine: `${label} on JellyMold: ${plural(summary.Films.Watched, 'movie', 'movies')}, `
        + `${plural(summary.Episodes.Watched, 'episode', 'episodes')}, ${figure(watchTime)} watched`,
      reason(section) {
        switch (section) {
          case 'series': return topSeries.length ? null : `No shows watched ${phrase}`;
          case 'films': return latestFilms.length ? null : `No movies watched ${phrase}`;
          case 'streaks': return streak ? null : `No streak ${phrase}`;
          case 'ratings':
            return average || [...topSeries, ...latestFilms].some(l => l.halfStars != null) ? null : `Nothing rated ${phrase}`;
          default: return null;
        }
      },
    };
  }

  // — Drawing pictures —

  const PICTURE_FONT = '-apple-system, BlinkMacSystemFont, "SF Pro Display", "Segoe UI", system-ui, Roboto, "Helvetica Neue", Arial, sans-serif';
  const pictureFont = (size, weight = 400) => `${weight} ${size}px ${PICTURE_FONT}`;
  const white = alpha => `rgba(255, 255, 255, ${alpha})`;
  const ACCENT_DARK = '#00a3db';

  /** A canvas `width` × `height` points, drawn at `scale` pixels a point. */
  function pictureCanvas(width, height, scale) {
    const canvas = document.createElement('canvas');
    canvas.width = Math.round(width * scale);
    canvas.height = Math.round(height * scale);
    canvas.className = 'picture';
    const ctx = canvas.getContext('2d');
    ctx.scale(scale, scale);
    ctx.textBaseline = 'alphabetic';
    return { canvas, ctx };
  }

  /** How far a font's letters rise above their baseline, and its line's height. */
  function metrics(ctx, size) {
    const measured = ctx.measureText('Hg');
    const ascent = measured.fontBoundingBoxAscent || size * 0.95;
    const descent = measured.fontBoundingBoxDescent || size * 0.24;
    return { ascent, line: ascent + descent };
  }

  /** A line cut to fit `width`, with "…" where it had to be. */
  function fitText(ctx, text, width) {
    if (ctx.measureText(text).width <= width) return text;
    let cut = text;
    while (cut.length > 1 && ctx.measureText(`${cut}…`).width > width) cut = cut.slice(0, -1);
    return `${cut.trimEnd()}…`;
  }

  /** Text broken into lines no wider than `width`, at most `max` of them, the last cut short where it must be. */
  function wrapText(ctx, text, width, max) {
    const lines = [];
    let line = '';
    for (const word of String(text).split(/\s+/).filter(Boolean)) {
      const longer = line ? `${line} ${word}` : word;
      if (!line || ctx.measureText(longer).width <= width) line = longer;
      else {
        lines.push(line);
        line = word;
      }
    }
    if (line) lines.push(line);
    if (lines.length > max) lines.splice(max - 1, lines.length, lines.slice(max - 1).join(' '));
    return lines.map(l => fitText(ctx, l, width));
  }

  /** A block of lines, `size` and `weight`, aligned in a column `x`…`x + width`; how tall it is, and drawing it. */
  function textBlock(ctx, lines, size, weight, colour, align, x, width) {
    ctx.font = pictureFont(size, weight);
    const m = metrics(ctx, size);
    return {
      height: m.line * lines.length,
      draw(top) {
        ctx.font = pictureFont(size, weight);
        ctx.fillStyle = colour;
        ctx.textAlign = align;
        const at = align === 'center' ? x + width / 2 : align === 'right' ? x + width : x;
        lines.forEach((text, i) => ctx.fillText(text, at, top + m.ascent + i * m.line));
        ctx.textAlign = 'left';
      },
    };
  }

  /** Blocks one beneath another, `gap` apart. */
  function stack(blocks, gap) {
    const kept = blocks.filter(Boolean);
    return {
      height: kept.reduce((total, b) => total + b.height, 0) + gap * Math.max(0, kept.length - 1),
      draw(top) {
        let y = top;
        for (const block of kept) {
          block.draw(y);
          y += block.height + gap;
        }
      },
    };
  }

  const spacer = (height, block) => ({ height: height + block.height, draw: top => block.draw(top + height) });

  /** Watching's mesh, as the page's Watched card draws it (stats.css, .hero): a sweep from violet to blue, four glows. */
  function drawWatchingGround(ctx, x, y, w, hgt) {
    const reach = (w + hgt) * Math.SQRT1_2 / 2;
    const cx = x + w / 2;
    const cy = y + hgt / 2;
    const sweep = ctx.createLinearGradient(cx - reach * Math.SQRT1_2, cy - reach * Math.SQRT1_2, cx + reach * Math.SQRT1_2, cy + reach * Math.SQRT1_2);
    sweep.addColorStop(0, '#7b4cad');
    sweep.addColorStop(0.55, '#3966af');
    sweep.addColorStop(1, '#2077a8');
    ctx.fillStyle = sweep;
    ctx.fillRect(x, y, w, hgt);
    for (const [px, py, colour, stop] of [[0.18, 0.12, [140, 82, 194], 0.58], [0.88, 0.18, [61, 104, 170], 0.52],
      [0.72, 0.78, [13, 119, 166], 0.58], [0.08, 0.92, [95, 57, 146], 0.55]]) {
      const gx = x + w * px;
      const gy = y + hgt * py;
      const rx = Math.SQRT2 * Math.max(gx - x, x + w - gx);
      const ry = Math.SQRT2 * Math.max(gy - y, y + hgt - gy);
      ctx.save();
      ctx.translate(gx, gy);
      ctx.scale(1, ry / rx);
      const glow = ctx.createRadialGradient(0, 0, 0, 0, 0, rx);
      glow.addColorStop(0, `rgba(${colour.join(', ')}, 1)`);
      glow.addColorStop(stop, `rgba(${colour.join(', ')}, 0)`);
      ctx.fillStyle = glow;
      ctx.fillRect(x - gx, (y - gy) * rx / ry, w, hgt * rx / ry);
      ctx.restore();
    }
  }

  function roundedRect(ctx, x, y, w, hgt, r) {
    ctx.beginPath();
    if (ctx.roundRect) ctx.roundRect(x, y, w, hgt, r);
    else ctx.rect(x, y, w, hgt);
  }

  function starPath(ctx, x, y, size) {
    const cx = x + size / 2;
    const cy = y + size * 0.54;
    const outer = size * 0.52;
    const inner = outer * 0.47;
    ctx.beginPath();
    for (let i = 0; i < 10; i++) {
      const r = i % 2 ? inner : outer;
      const a = -Math.PI / 2 + (i * Math.PI) / 5;
      ctx.lineTo(cx + r * Math.cos(a), cy + r * Math.sin(a));
    }
    ctx.closePath();
  }

  /** Five stars filled in halves, the app's StarRow: gold where `filled` is not given. Returns their width. */
  function drawStars(ctx, x, y, size, halfStars, filled, empty) {
    const gap = size * 0.18;
    for (let i = 0; i < 5; i++) {
      const sx = x + i * (size + gap);
      const fill = Math.min(1, Math.max(0, (halfStars - i * 2) / 2));
      ctx.save();
      ctx.lineJoin = 'round';
      ctx.lineWidth = size * 0.08;
      starPath(ctx, sx, y, size);
      ctx.fillStyle = empty;
      ctx.strokeStyle = empty;
      ctx.fill();
      ctx.stroke();
      if (fill > 0) {
        ctx.beginPath();
        ctx.rect(sx - size * 0.1, y - size * 0.1, size * 0.1 + size * fill, size * 1.2);
        ctx.clip();
        let colour = filled;
        if (!colour) {
          colour = ctx.createLinearGradient(sx, y, sx + size, y + size);
          colour.addColorStop(0, 'rgb(255, 204, 69)');
          colour.addColorStop(1, 'rgb(255, 140, 46)');
        }
        starPath(ctx, sx, y, size);
        ctx.fillStyle = colour;
        ctx.strokeStyle = colour;
        ctx.fill();
        ctx.stroke();
      }
      ctx.restore();
    }
    return 5 * size + 4 * gap;
  }

  function drawCrown(ctx, x, y, size) {
    ctx.save();
    ctx.fillStyle = 'rgb(255, 204, 77)';
    ctx.beginPath();
    const at = (px, py) => [x + px * size, y + py * size];
    ctx.moveTo(...at(0.06, 0.82));
    ctx.lineTo(...at(0.02, 0.28));
    ctx.lineTo(...at(0.3, 0.52));
    ctx.lineTo(...at(0.5, 0.12));
    ctx.lineTo(...at(0.7, 0.52));
    ctx.lineTo(...at(0.98, 0.28));
    ctx.lineTo(...at(0.94, 0.82));
    ctx.closePath();
    ctx.fill();
    ctx.fillRect(x + size * 0.08, y + size * 0.88, size * 0.84, size * 0.12);
    ctx.restore();
  }

  let markArtwork = null;
  function loadImage(src) {
    return new Promise(resolve => {
      const image = new Image();
      image.decoding = 'async';
      image.onload = () => resolve(image);
      image.onerror = () => resolve(null);
      image.src = src;
    });
  }

  /** JellyMold's icon as the page's banner draws it: the artwork on its teal gradient. */
  async function drawAppIcon(ctx, x, y, size, radius) {
    if (!markArtwork) markArtwork = await loadImage('Stats/jellymold.png');
    ctx.save();
    roundedRect(ctx, x, y, size, size, radius);
    const teal = ctx.createLinearGradient(x, y, x, y + size * 0.7);
    teal.addColorStop(0, '#40c1ac');
    teal.addColorStop(1, '#53c2d0');
    ctx.fillStyle = teal;
    ctx.fill();
    if (markArtwork) {
      const w = size * 0.52;
      const hgt = w * (markArtwork.naturalHeight / markArtwork.naturalWidth || 1);
      ctx.drawImage(markArtwork, x + (size - w) / 2, y + (size - hgt) / 2, w, hgt);
    }
    ctx.restore();
  }

  /**
    The stats card (StatsCard in the app): 600 points wide, drawn at twice that, at least 450 high and growing with what
    is switched on. On watching's gradient, white ink; the title centred over a rule, the three figures each centred in a
    third, the period's average stars where ratings are on, and the total watch time under a second rule. Each addition
    full width beneath a rule of its own, and JellyMold's mark centred at the foot.
  */
  async function drawStatsCard(content, chosen) {
    const W = 600, MIN = 450, INSET = 54, K = 54 / 34;
    const column = W - INSET * 2;
    const shown = CARD_SECTIONS.filter(section => chosen.has(section) && !content.reason(section));
    const ratingsOn = shown.includes('ratings');
    const m = pictureCanvas(1, 1, 1).ctx;
    const ruleOn = ctx => ({ height: 1.5, draw: top => { ctx.fillStyle = white(0.2); ctx.fillRect(INSET, top, column, 1.5); } });

    // Built twice: once to measure on a scrap canvas, once to draw on the card at the height that gave.
    function build(ctx) {
      const blocks = [];
      const core = [];
      ctx.font = pictureFont(22 * K, 700);
      core.push(textBlock(ctx, wrapText(ctx, content.title, column, 2), 22 * K, 700, white(1), 'center', INSET, column));
      core.push(ruleOn(ctx));
      core.push(figuresBlock(ctx, content.figures, 34 * K, INSET, column));
      if (ratingsOn && content.average) {
        const words = content.average.count === 1 ? 'From 1 rating' : `Average of ${number.format(content.average.count)} ratings`;
        const label = textBlock(ctx, [words], 13 * K, 500, white(1), 'center', INSET, column);
        const starsWidth = 5 * 38 + 4 * 38 * 0.18;
        core.push(spacer(4, stack([
          { height: 38, draw: top => drawStars(ctx, INSET + (column - starsWidth) / 2, top, 38, content.average.halfStars, null, white(0.18)) },
          label,
        ], 6)));
      }
      if (content.watchTime > 0) {
        core.push(ruleOn(ctx));
        core.push(totalBlock(ctx, 'Total watch time: ', figure(content.watchTime), 22 * K, INSET, column));
      }
      blocks.push(stack(core, 14 * K));
      for (const section of shown) {
        if (section === 'ratings') continue;   // not a part of its own: switched on, it goes into the others
        const addition = additionBlock(ctx, section, content, ratingsOn, INSET, column);
        if (addition) blocks.push(ruleOn(ctx), addition);
      }
      return blocks;
    }

    const measured = build(m);
    const contentHeight = stack(measured, 22).height;
    const markHeight = 22;
    const height = Math.min(MIN * 6, Math.max(MIN, Math.ceil(40 + contentHeight + 22 + 8 + markHeight + 32)));
    const { canvas, ctx } = pictureCanvas(W, height, 2);
    drawWatchingGround(ctx, 0, 0, W, height);
    const blocks = build(ctx);
    const body = stack(blocks, 22);
    // The card alone is the core, centred in its height; with additions, the core at the top.
    const top = shown.some(s => s !== 'ratings') ? 40 : 40 + Math.max(0, (height - 40 - 32 - markHeight - 30 - body.height) / 2);
    body.draw(top);
    await drawMark(ctx, W / 2, height - 32 - markHeight, 22, 14, 0.8, 'center');
    return canvas;
  }

  /** Figures each centred in an equal share of the width, the value over what it is. */
  function figuresBlock(ctx, list, size, x, width) {
    const gap = 12;
    const each = (width - gap * (list.length - 1)) / list.length;
    const labelSize = size * 13 / 34;
    ctx.font = pictureFont(labelSize, 500);
    const labels = list.map(f => wrapText(ctx, f.label, each, 2));
    const labelMetrics = metrics(ctx, labelSize);
    ctx.font = pictureFont(size, 700);
    const valueMetrics = metrics(ctx, size);
    const tallest = Math.max(...labels.map(l => l.length));
    return {
      height: valueMetrics.line + 2 + labelMetrics.line * tallest,
      draw(top) {
        list.forEach((f, i) => {
          const centre = x + i * (each + gap) + each / 2;
          ctx.textAlign = 'center';
          ctx.fillStyle = white(1);
          // Shrunk to fit its third, as the app's figures shrink to half their size at most.
          let valueSize = size;
          ctx.font = pictureFont(valueSize, 700);
          while (ctx.measureText(f.value).width > each && valueSize > size / 2) ctx.font = pictureFont(--valueSize, 700);
          ctx.fillText(f.value, centre, top + valueMetrics.ascent);
          ctx.font = pictureFont(labelSize, 500);
          labels[i].forEach((line, j) => ctx.fillText(line, centre, top + valueMetrics.line + 2 + labelMetrics.ascent + j * labelMetrics.line));
        });
        ctx.textAlign = 'left';
      },
    };
  }

  /** "Total watch time: **8h 45m**", centred, the figure bold. */
  function totalBlock(ctx, words, value, size, x, width) {
    ctx.font = pictureFont(size, 400);
    const m = metrics(ctx, size);
    return {
      height: m.line,
      draw(top) {
        let fontSize = size;
        const widths = () => {
          ctx.font = pictureFont(fontSize, 400);
          const a = ctx.measureText(words).width;
          ctx.font = pictureFont(fontSize, 700);
          return [a, ctx.measureText(value).width];
        };
        let [a, b] = widths();
        while (a + b > width && fontSize > size * 0.6) [a, b] = (fontSize -= 1, widths());
        const start = x + (width - a - b) / 2;
        ctx.fillStyle = white(1);
        ctx.textAlign = 'left';
        ctx.font = pictureFont(fontSize, 400);
        ctx.fillText(words, start, top + m.ascent);
        ctx.font = pictureFont(fontSize, 700);
        ctx.fillText(value, start + a, top + m.ascent);
      },
    };
  }

  /** One of the card's additions: a list of series or films, or the streak. */
  function additionBlock(ctx, section, content, ratingsOn, x, width) {
    const heading = text => textBlock(ctx, [text], 18, 600, white(0.8), 'center', x, width);
    if (section === 'streaks') {
      const streak = content.streak;
      if (!streak) return null;
      const parts = [heading('Watching streak'), textBlock(ctx, [days(streak.current)], 48, 700, white(1), 'center', x, width)];
      // Only where it says something new: a streak that is the longest would repeat its own number.
      if (streak.longest !== streak.current) parts.push(textBlock(ctx, [`Longest: ${days(streak.longest)}`], 24, 500, white(0.88), 'center', x, width));
      return stack(parts, 6);
    }
    let title;
    let ranked;
    if (section === 'series') {
      title = 'Top shows';
      ranked = crowned(ratingsOn ? content.topSeriesByRating : content.topSeries, content.bestSeries);
    } else {
      // Top films once ratings order them and one of them is rated; Latest films otherwise.
      const byStars = ratingsOn && content.topFilmsByRating.some(l => l.halfStars != null);
      title = byStars ? 'Top movies' : 'Latest movies';
      ranked = crowned(byStars ? content.topFilmsByRating : content.latestFilms, content.bestFilm);
    }
    const rows = ranked.lines.map(line => listRow(ctx, line, ratingsOn, x, width));
    if (ratingsOn && ranked.elsewhere && ranked.elsewhere.halfStars != null) {
      const top = ranked.elsewhere;
      ctx.font = pictureFont(22, 500);
      const words = textBlock(ctx, wrapText(ctx, `Top rated: ${top.part ? `${top.name}, ${top.part}` : top.name}`, width, 2), 22, 500, white(0.88), 'left', x, width);
      rows.push(spacer(4, stack([words, rowStars(ctx, top.halfStars, true, null, x, width)], 5)));
    }
    return stack([heading(title), ...rows], 14);
  }

  /** A row: the name at the left, wrapping onto a second line if it must, its figure at the right, level with its first line. */
  function listRow(ctx, line, ratingsOn, x, width) {
    ctx.font = pictureFont(25, 400);
    const detailWidth = line.detail ? ctx.measureText(line.detail).width : 0;
    const nameWidth = width - detailWidth - (line.detail ? 16 : 0);
    ctx.font = pictureFont(26, 600);
    const nameMetrics = metrics(ctx, 26);
    const name = textBlock(ctx, wrapText(ctx, line.name, nameWidth, 2), 26, 600, white(1), 'left', x, nameWidth);
    const parts = [name];
    if (ratingsOn && line.halfStars != null) parts.push(rowStars(ctx, line.halfStars, Boolean(line.top), line.part, x, nameWidth));
    const left = stack(parts, 5);
    return {
      height: left.height,
      draw(top) {
        left.draw(top);
        if (line.detail) {
          ctx.font = pictureFont(25, 400);
          ctx.fillStyle = white(0.88);
          ctx.textAlign = 'right';
          ctx.fillText(line.detail, x + width, top + nameMetrics.ascent);
          ctx.textAlign = 'left';
        }
      },
    };
  }

  /** A row's own rating, small and white: a crown first for the top rated, and which part of the show it is for after. */
  function rowStars(ctx, halfStars, isTop, part, x, width) {
    return {
      height: 18,
      draw(top) {
        let at = x;
        if (isTop) {
          drawCrown(ctx, at, top + 1.5, 15);
          at += 15 + 6;
        }
        at += drawStars(ctx, at, top + 1, 16, halfStars, white(1), white(0.25)) + 6;
        if (part) {
          ctx.font = pictureFont(18, 500);
          ctx.fillStyle = white(0.8);
          ctx.fillText(fitText(ctx, part, x + width - at - 4), at + 4, top + 15);
        }
      },
    };
  }

  /** JellyMold's mark: its icon and its name, `align`ed on `x`, its top at `y`. */
  async function drawMark(ctx, x, y, size, textSize, alpha, align) {
    ctx.font = pictureFont(textSize, 600);
    const words = 'JellyMold';
    const wordsWidth = ctx.measureText(words).width;
    const gap = size * 7 / 22;
    const total = size + gap + wordsWidth;
    const left = align === 'center' ? x - total / 2 : x - total;
    await drawAppIcon(ctx, left, y, size, size * 0.2237);
    ctx.font = pictureFont(textSize, 600);
    ctx.fillStyle = white(alpha);
    ctx.textAlign = 'left';
    ctx.fillText(words, left + size + gap, y + size / 2 + textSize * 0.36);
  }

  // — The watch history: a calendar and a chart (HistoryCalendarView.swift, HistoryChartView.swift, 2026-12-08) —

  /*
    The app's watch history a day at a time: a month's calendar with each day's posters stacked like a hand of cards, and
    a bar chart of how many things were watched each day of a month or each week of a year. Each is followed by what the
    month or year adds up to (HistorySummaryCard.swift) and a Share button for a picture of the two (HistoryShare.swift).
    Both follow an All / Films / TV choice. A day runs 04:00 to 04:00, as the streaks' do; the plugin sends each title
    once a day.
  */
  const HISTORY_VIEW = 'jellymold-stats-history-view';
  const HISTORY_SHOWS = 'jellymold-stats-history-filter';
  const CHART_SPAN = 'jellymold-stats-chart-span';
  const UNFINISHED = 'jellymold-stats-history-unfinished';
  /** The summary's *Include unfinished* switch (2026-12-10, the app's): on unless switched off in this browser. */
  const includesUnfinished = () => read(localStorage, UNFINISHED) !== 'off';
  const where = { calendarMonth: null, chartMonth: null, chartYear: null };

  /** The first day of the week here: from the browser where it knows, else Sunday for the places that start there. */
  const FIRST_WEEKDAY = (() => {
    try {
      const locale = new Intl.Locale(navigator.language);
      const info = typeof locale.getWeekInfo === 'function' ? locale.getWeekInfo() : locale.weekInfo;
      if (info && info.firstDay) return info.firstDay % 7;
    } catch { /* an older browser */ }
    return /^en(-(US|CA|PH|IN|ZA))?$|^(ja|ko|he|pt-BR|es-MX|zh-TW)/i.test(navigator.language) ? 0 : 1;
  })();

  const dayKey = date => `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
  const addDays = (date, count) => new Date(date.getFullYear(), date.getMonth(), date.getDate() + count);
  const monthStart = date => new Date(date.getFullYear(), date.getMonth(), 1);
  const yearStart = date => new Date(date.getFullYear(), 0, 1);
  const weekStart = date => addDays(date, -((date.getDay() - FIRST_WEEKDAY + 7) % 7));
  /** The day a moment belongs to, as the stats count days: 04:00 to 04:00. */
  const watchDay = moment => startOfDay(new Date(moment.getTime() - 4 * 3600000));
  const monthName = (date, year = true) => date.toLocaleDateString(undefined, year ? { month: 'long', year: 'numeric' } : { month: 'long' });
  const rate = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });

  /** Every day with something watched on it, fetched once a visit for each person. */
  async function allDays() {
    if (state.days && state.days.person === state.person) return state.days.list;
    const person = state.person;
    const answer = await ask(`JellyMold/v1/Days?tz=${encodeURIComponent(state.zone)}${forPerson(person)}`);
    const list = (answer.Days || []).map(d => ({
      key: d.Day,
      entries: d.Entries.map(e => ({ item: e.Item, at: new Date(e.At), key: d.Day, isSeries: e.Item.Type === 'Episode', finished: Boolean(e.FinishedThatDay) })),
    }));
    if (state.person === person) state.days = { person, list };
    return list;
  }

  async function watchHistory() {
    document.title = 'Watch history · JellyMold stats';
    const top = heading('Watch history', self() ? null : personName());
    show(backLink(), top, h('p', { class: 'loading' }, 'Loading…'));
    scrollPage(0);
    const person = state.person;
    let list;
    try {
      list = await allDays();
    } catch (error) {
      if (error instanceof Refusal && error.status === 401) return signedOut();
      if (state.person === person) show(backLink(), top, failure(error, () => watchHistory()));
      return;
    }
    if (route() !== 'history' || state.person !== person) return;
    drawHistory(list);
  }

  /** The page again, where it was: after a change of view, of what is shown, or of the month. */
  function redrawHistory() {
    if (route() !== 'history' || !state.days || state.days.person !== state.person) return;
    const y = scroller.scrollY;
    drawHistory(state.days.list);
    scroller.scrollTo(0, y);
  }

  function drawHistory(list) {
    const mode = read(localStorage, HISTORY_VIEW) === 'chart' ? 'chart' : 'calendar';
    const kept = read(localStorage, HISTORY_SHOWS);
    const filter = kept === 'films' || kept === 'tv' ? kept : 'all';
    const byDay = new Map();
    for (const d of list) {
      const entries = d.entries.filter(e => filter === 'all' || (filter === 'tv') === e.isSeries);
      if (entries.length) byDay.set(d.key, entries);
    }
    const controls = h('div', { class: 'history-controls' },
      segmented('View', [['calendar', 'Calendar'], ['chart', 'Chart']], mode, value => {
        write(localStorage, HISTORY_VIEW, value);
        redrawHistory();
      }),
      segmented('Movies or shows', [['all', 'All'], ['films', 'Movies'], ['tv', 'Shows']], filter, value => {
        write(localStorage, HISTORY_SHOWS, value);
        redrawHistory();
      }));
    const view = mode === 'chart' ? chartView(byDay, filter) : calendarView(byDay, filter);
    show(backLink(), heading('Watch history', self() ? null : personName()), controls, ...view);
  }

  /** The months (or years) with something in them, oldest first: the only ones the chart pages to. */
  function periodsWith(byDay, start) {
    const seen = new Map();
    for (const key of byDay.keys()) {
      const first = start(day(key));
      seen.set(first.getTime(), first);
    }
    return [...seen.values()].sort((a, b) => a - b);
  }

  /** The heading over the calendar and the chart: its name, which chooses among the periods with something in them, and arrows. */
  function pageHeader({ title, options, current, label, choose, back, forward }) {
    const select = h('select', { class: 'period-name', 'aria-label': 'Choose another', onchange: event => choose(new Date(Number(event.target.value))) },
      (options.some(o => o.getTime() === current.getTime()) ? options : [...options, current].sort((a, b) => a - b))
        .map(option => h('option', { value: String(option.getTime()), selected: option.getTime() === current.getTime() }, label(option))));
    return h('div', { class: 'history-head' },
      h('label', { class: 'period-pick' }, h('span', { class: 'period-title' }, title, icon('down')), select),
      h('div', { class: 'arrows' },
        h('button', { type: 'button', class: 'arrow', 'aria-label': 'Previous', disabled: !back, onclick: back || null }, icon('left')),
        h('button', { type: 'button', class: 'arrow', 'aria-label': 'Next', disabled: !forward, onclick: forward || null }, icon('right'))));
  }

  // — The calendar —

  function calendarView(byDay, filter) {
    const thisMonth = monthStart(new Date());
    const months = periodsWith(byDay, monthStart);
    const first = months.length && months[0] < thisMonth ? months[0] : thisMonth;
    let month = where.calendarMonth || thisMonth;
    if (month < first) month = first;
    if (month > thisMonth) month = thisMonth;
    where.calendarMonth = month;
    const go = to => { where.calendarMonth = to; redrawHistory(); };
    const previous = new Date(month.getFullYear(), month.getMonth() - 1, 1);
    const next = new Date(month.getFullYear(), month.getMonth() + 1, 1);

    const header = pageHeader({
      title: monthName(month),
      options: months,
      current: month,
      label: option => monthName(option),
      choose: go,
      back: month > first ? () => go(previous) : null,
      forward: month < thisMonth ? () => go(next) : null,
    });
    const parts = [header, filterNote(filter), calendarGrid(month, byDay)];
    // Shown whenever the month has anything, so switching *Include unfinished* off cannot take the switch away with it.
    if (!historySummary(byDay, month, next, true).empty) {
      const summary = historySummary(byDay, month, next, includesUnfinished());
      const title = `Watched in ${monthName(month, false)}`;
      parts.push(summaryCard(summary, title, filter), unfinishedSwitch());
      parts.push(shareWide(() => historyPicture(summary, title, filter, { kind: 'calendar', month, byDay },
        `JellyMold ${monthName(month)}.png`)));
    }
    return parts;
  }

  /** "Movies only" or "Shows only", with a way back to everything, while the choice narrows what is counted. */
  function filterNote(filter) {
    if (filter === 'all') return null;
    return h('p', { class: 'filter-note' }, h('span', null, filter === 'films' ? 'Movies only' : 'Shows only'),
      h('button', { type: 'button', class: 'link-button', onclick: () => {
        write(localStorage, HISTORY_SHOWS, 'all');
        redrawHistory();
      } }, 'Show all'));
  }

  /** The whole weeks a month touches, the days either side greyed. */
  function gridDays(month) {
    const first = weekStart(month);
    const last = new Date(month.getFullYear(), month.getMonth() + 1, 0);
    const days = [];
    for (let d = first; d <= last || days.length % 7; d = addDays(d, 1)) days.push(d);
    return days;
  }

  const weekdayNames = () => Array.from({ length: 7 }, (_, i) =>
    new Date(2023, 0, 1 + ((FIRST_WEEKDAY + i) % 7)).toLocaleDateString(undefined, { weekday: 'narrow' }));
  const weekdayFull = () => Array.from({ length: 7 }, (_, i) =>
    new Date(2023, 0, 1 + ((FIRST_WEEKDAY + i) % 7)).toLocaleDateString(undefined, { weekday: 'long' }));

  function calendarGrid(month, byDay) {
    const today = dayKey(watchDay(new Date()));
    const full = weekdayFull();
    const names = h('div', { class: 'weekdays', 'aria-hidden': 'true' }, weekdayNames().map((n, i) => h('span', { title: full[i] }, n)));
    const cells = gridDays(month).map(date => {
      const key = dayKey(date);
      const entries = byDay.get(key) || [];
      const inMonth = date.getMonth() === month.getMonth();
      const label = date.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' });
      const inside = [h('span', { class: 'day-number' }, String(date.getDate())), entries.length ? posterStack(entries) : null];
      const className = ['day', inMonth ? '' : 'outside', key === today ? 'today' : ''].filter(Boolean).join(' ');
      return entries.length
        ? h('button', { type: 'button', class: className, 'aria-label': `${label}: ${entries.length} watched`, onclick: () => openDay(key, entries) }, inside)
        : h('div', { class: className, 'aria-label': `${label}: nothing watched`, role: 'img' }, inside);
    });
    return h('div', { class: 'calendar' }, names, h('div', { class: 'days' }, cells));
  }

  /** The latest entry of each title, latest first: five episodes of one show are one poster, not five. */
  function titlesOf(entries) {
    const seen = new Set();
    return entries.slice().sort((a, b) => b.at - a.at).filter(e => {
      const key = e.isSeries ? `show|${id(e.item.SeriesId) || e.item.SeriesName}` : `film|${id(e.item.Id)}`;
      if (seen.has(key)) return false;
      seen.add(key);
      return true;
    });
  }

  /** A poster: a film's own, or an episode's show's. None for something no longer in the library. */
  function posterUrl(item, width) {
    const target = item.Type === 'Episode' ? item.SeriesId : item.Id;
    if (!target || !item.InLibrary) return null;
    return at(`Items/${id(target)}/Images/Primary?fillWidth=${width}&fillHeight=${Math.round(width * 1.5)}&quality=85`);
  }

  function poster(item, width, className) {
    const src = posterUrl(item, width * 2);
    if (!src) return h('span', { class: `${className} blank`, 'aria-hidden': 'true' });
    const image = h('img', { class: className, src, alt: '', loading: 'lazy', decoding: 'async' });
    image.addEventListener('error', () => image.replaceWith(h('span', { class: `${className} blank`, 'aria-hidden': 'true' })));
    return image;
  }

  /** A day's posters as a closed hand of cards: two titles at most, the latest on top, and how many in all where there are more. */
  function posterStack(entries) {
    const visible = titlesOf(entries).slice(0, 2).reverse();
    return h('span', { class: `stack stack-${visible.length}`, 'aria-hidden': 'true' },
      visible.map(e => poster(e.item, 27, 'mini')),
      entries.length > visible.length ? h('span', { class: 'badge' }, String(entries.length)) : null);
  }

  /** A day's list, in a card over the calendar or the chart: what was watched, each row opening its page. */
  function openDay(key, entries) {
    const date = day(key);
    const title = date.toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' });
    openDialog('day-sheet', title, [h('h2', null, title), h('ul', { class: 'list' }, entries.slice().sort((a, b) => b.at - a.at).map(dayRow))]);
  }

  /** "Watched 3 days ago · 21 Nov", and where it has left the library, saying so. */
  function dayRow(entry) {
    const item = entry.item;
    const episode = entry.isSeries;
    const detail = episode ? episodeLine(item) : (item.ProductionYear != null ? String(item.ProductionYear) : null);
    const when = `Watched ${relative(entry.at)} · ${day(entry.key).toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}`;
    return row(item.InLibrary ? itemPage(episode ? item.SeriesId : item.Id) : null, h('div', { class: 'with-poster' },
      poster(item, 40, 'row-poster'),
      h('div', { class: 'row-text' },
        h('div', { class: 'line' }, h('span', { class: 'strong' }, episode ? (item.SeriesName || item.Name) : item.Name)),
        detail ? h('div', { class: 'line sub' }, h('span', null, detail)) : null,
        h('div', { class: 'line sub' }, h('span', null, item.InLibrary ? when : `${when} · No longer in your library`)))));
  }

  // — The chart —

  function chartView(byDay, filter) {
    const span = read(localStorage, CHART_SPAN) === 'year' ? 'year' : 'month';
    const isMonth = span === 'month';
    const options = periodsWith(byDay, isMonth ? monthStart : yearStart);
    let current = (isMonth ? where.chartMonth : where.chartYear) || (isMonth ? monthStart : yearStart)(new Date());
    // Onto a period with something in it where the one showing has none: the latest at or before it.
    if (options.length && !options.some(o => o.getTime() === current.getTime())) {
      current = options.filter(o => o <= current).pop() || options[0];
    }
    const remember = to => { if (isMonth) where.chartMonth = to; else where.chartYear = to; };
    remember(current);
    const go = to => { remember(to); redrawHistory(); };
    const before = options.filter(o => o < current).pop();
    const after = options.find(o => o > current);
    const end = isMonth ? new Date(current.getFullYear(), current.getMonth() + 1, 1) : new Date(current.getFullYear() + 1, 0, 1);
    const title = isMonth ? monthName(current) : String(current.getFullYear());

    // The bars: each day of the month, or each week of the year, with how many things were watched in it.
    let bars;
    if (isMonth) {
      bars = [];
      for (let d = current; d < end; d = addDays(d, 1)) bars.push({ start: d, count: (byDay.get(dayKey(d)) || []).length });
    } else {
      const weeks = new Map();
      for (const [key, entries] of byDay) {
        const d = day(key);
        if (d < current || d >= end) continue;
        const week = weekStart(d);
        const known = weeks.get(week.getTime()) || { start: week, count: 0 };
        known.count += entries.length;
        weeks.set(week.getTime(), known);
      }
      bars = [...weeks.values()].sort((a, b) => a.start - b.start);
    }
    const total = bars.reduce((sum, b) => sum + b.count, 0);
    const when = isMonth ? monthName(current, false) : String(current.getFullYear());
    const caption = total === 0 ? `Nothing watched in ${when}` : `${number.format(total)} watched in ${when}`;

    const parts = [
      pageHeader({
        title, options, current,
        label: option => (isMonth ? monthName(option) : String(option.getFullYear())),
        choose: go,
        back: before ? () => go(before) : null,
        forward: after ? () => go(after) : null,
      }),
      filterNote(filter),
      segmented('Span', [['month', 'Month'], ['year', 'Year']], span, value => {
        write(localStorage, CHART_SPAN, value);
        redrawHistory();
      }),
      barChart(bars, { start: current, end, isMonth, caption, byDay }),
    ];
    if (!historySummary(byDay, current, end, true).empty) {
      const summary = historySummary(byDay, current, end, includesUnfinished());
      const heading = `Watched in ${title}`;
      parts.push(summaryCard(summary, heading, filter), unfinishedSwitch());
      parts.push(shareWide(() => historyPicture(summary, heading, filter, { kind: 'chart', bars, start: current, end, isMonth, caption },
        `JellyMold ${title}.png`)));
    }
    return parts;
  }

  /**
    The chart's vertical axis (the app's rule, 2026-12-08): the top is never the tallest bar's own number. Ticks come in
    a round step — 1, 2, 5, 10, 20, 50 — about four of them, and the axis runs to the first tick at or above the tallest
    bar; where that tick is the tallest bar, half a step more.
  */
  function chartScale(highest) {
    if (highest <= 0) return { step: 1, top: 4, ticks: [0, 1, 2, 3, 4] };
    const raw = highest / 4;
    const magnitude = 10 ** Math.floor(Math.log10(Math.max(raw, 1)));
    const step = Math.max(1, [1, 2, 5, 10].map(n => n * magnitude).find(n => n >= raw) || 10 * magnitude);
    const lastTick = Math.ceil(highest / step) * step;
    const top = lastTick === highest ? highest + step / 2 : lastTick;
    const ticks = [];
    for (let t = 0; t <= top; t += step) ticks.push(t);
    return { step, top, ticks };
  }

  const SVG = 'http://www.w3.org/2000/svg';
  function svg(tag, attributes) {
    const node = document.createElementNS(SVG, tag);
    for (const [key, value] of Object.entries(attributes || {})) node.setAttribute(key, value);
    return node;
  }

  /** Where each bar and label goes, shared by the page's chart and the picture's. */
  function chartLayout(bars, { start, end, isMonth }, width, height) {
    const scale = chartScale(Math.max(0, ...bars.map(b => b.count)));
    const left = 30;
    const bottom = 22;
    const plot = { x: left, y: 6, w: width - left - 4, h: height - bottom - 6 };
    const span = end - start;
    const x = date => plot.x + ((date - start) / span) * plot.w;
    const unit = isMonth ? 86400000 : 7 * 86400000;
    const barWidth = Math.max(2, (unit / span) * plot.w * 0.68);
    const y = count => plot.y + plot.h - (count / scale.top) * plot.h;
    const placed = bars.map(b => {
      const centre = x(new Date(b.start.getTime() + unit / 2));
      return { ...b, centre, left: centre - barWidth / 2, width: barWidth, top: y(b.count) };
    });
    const marks = [];
    if (isMonth) {
      for (let d = start; d < end; d = addDays(d, 7)) marks.push({ at: x(d), text: String(d.getDate()), centred: false });
    } else {
      for (let m = 0; m < 12; m++) {
        const from = new Date(start.getFullYear(), m, 1);
        const to = new Date(start.getFullYear(), m + 1, 1);
        marks.push({ at: x(from), text: from.toLocaleDateString(undefined, { month: 'narrow' }), centred: true, middle: (x(from) + x(to)) / 2 });
      }
    }
    return { scale, plot, y, placed, marks };
  }

  /** The width the page has for the chart, so its labels are drawn at their own size, not shrunk with it on a phone. */
  function chartWidth() {
    const style = getComputedStyle(main);
    return Math.max(280, Math.round(main.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight)));
  }

  let drawnWidth = 0;
  let resizing = null;
  window.addEventListener('resize', () => {
    clearTimeout(resizing);
    resizing = setTimeout(() => {
      if (route() === 'history' && document.querySelector('.chart') && Math.abs(chartWidth() - drawnWidth) > 24) redrawHistory();
    }, 150);
  });

  function barChart(bars, options) {
    const { isMonth, caption, byDay } = options;
    const width = chartWidth();
    drawnWidth = width;
    const height = 260;
    const layout = chartLayout(bars, options, width, height);
    const { plot, y, placed, marks, scale } = layout;
    const chart = svg('svg', { viewBox: `0 0 ${width} ${height}`, width, height, class: 'chart', role: 'img',
      'aria-label': `${caption}, ${isMonth ? 'by day' : 'by week'}` });
    for (const tick of scale.ticks) {
      chart.append(svg('line', { x1: plot.x, x2: plot.x + plot.w, y1: y(tick), y2: y(tick), class: 'grid' }));
      const label = svg('text', { x: plot.x - 8, y: y(tick) + 4, class: 'axis', 'text-anchor': 'end' });
      label.textContent = number.format(tick);
      chart.append(label);
    }
    for (const mark of marks) {
      chart.append(svg('line', { x1: mark.at, x2: mark.at, y1: plot.y, y2: plot.y + plot.h, class: 'grid' }));
      const label = svg('text', { x: mark.centred ? mark.middle : mark.at + 2, y: plot.y + plot.h + 16, class: 'axis',
        'text-anchor': mark.centred ? 'middle' : 'start' });
      label.textContent = mark.text;
      chart.append(label);
    }
    const thread = svg('line', { class: 'thread', visibility: 'hidden' });
    chart.append(thread);
    const rects = placed.map(b => {
      const rect = svg('rect', { x: b.left, y: b.top, width: b.width, height: Math.max(0, plot.y + plot.h - b.top), rx: Math.min(2, b.width / 2), class: 'bar' });
      chart.append(rect);
      return rect;
    });

    // Reading a bar: pointing at it, or tapping it, raises a bubble over it with its number and dims the others; in a
    // month the bubble opens that day's list. The arrow keys move along the bars once the chart has focus.
    const bubble = h('div', { class: 'bubble', hidden: true });
    const spoken = h('p', { class: 'visually-hidden', 'aria-live': 'polite' });
    const captionLine = h('p', { class: 'chart-caption' }, caption);
    const wrap = h('div', { class: 'chart-wrap' }, captionLine, chart, bubble, spoken);
    let selected = -1;
    let pinned = false;
    const describe = b => (isMonth
      ? b.start.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' })
      : `Week of ${b.start.toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}`);
    function choose(index) {
      selected = index;
      rects.forEach((rect, i) => rect.classList.toggle('dim', index >= 0 && i !== index));
      captionLine.classList.toggle('covered', index >= 0);
      if (index < 0) {
        bubble.hidden = true;
        thread.setAttribute('visibility', 'hidden');
        return;
      }
      const b = placed[index];
      const words = b.count === 0 ? 'Nothing watched' : `${number.format(b.count)} watched`;
      const opens = isMonth && b.count > 0;
      bubble.replaceChildren(h(opens ? 'button' : 'div', { type: opens ? 'button' : null, class: 'bubble-inner',
        onclick: opens ? () => openDay(dayKey(b.start), byDay.get(dayKey(b.start)) || []) : null },
        h('span', { class: 'bubble-text' }, h('span', { class: 'bubble-count' }, words), h('span', { class: 'bubble-date' }, describe(b))),
        opens ? icon('chevron') : null));
      bubble.hidden = false;
      const across = wrap.clientWidth;
      const half = bubble.offsetWidth / 2;
      bubble.style.left = `${Math.min(Math.max((b.centre / width) * across, half), across - half)}px`;
      thread.setAttribute('x1', b.centre);
      thread.setAttribute('x2', b.centre);
      thread.setAttribute('y1', 0);
      thread.setAttribute('y2', Math.max(0, b.top));
      thread.setAttribute('visibility', 'visible');
      spoken.textContent = `${words}, ${describe(b)}`;
    }
    const barAt = event => {
      const box = chart.getBoundingClientRect();
      const px = ((event.clientX - box.left) / box.width) * width;
      let best = -1;
      placed.forEach((b, i) => { if (Math.abs(b.centre - px) <= Math.max(b.width, 6) && (best < 0 || Math.abs(b.centre - px) < Math.abs(placed[best].centre - px))) best = i; });
      return best;
    };
    chart.addEventListener('pointermove', event => {
      if (event.pointerType !== 'mouse' || pinned) return;
      const index = barAt(event);
      if (index >= 0 && index !== selected) choose(index);
    });
    chart.addEventListener('click', event => {
      const index = barAt(event);
      if (index < 0 || (index === selected && pinned) || placed[index].count === 0) {
        pinned = false;
        choose(-1);
      } else {
        pinned = true;
        choose(index);
      }
    });
    wrap.addEventListener('pointerleave', event => {
      if (event.pointerType === 'mouse' && !pinned) choose(-1);
    });
    chart.setAttribute('tabindex', '0');
    chart.addEventListener('keydown', event => {
      if (!placed.length) return;
      if (event.key === 'ArrowRight' || event.key === 'ArrowLeft') {
        event.preventDefault();
        pinned = true;
        const step = event.key === 'ArrowRight' ? 1 : -1;
        choose(selected < 0 ? (step > 0 ? 0 : placed.length - 1) : Math.min(placed.length - 1, Math.max(0, selected + step)));
      } else if (event.key === 'Escape') {
        pinned = false;
        choose(-1);
      } else if (event.key === 'Enter' && selected >= 0 && isMonth && placed[selected].count > 0) {
        openDay(dayKey(placed[selected].start), byDay.get(dayKey(placed[selected].start)) || []);
      }
    });
    return wrap;
  }

  // — What a month or a year adds up to (HistorySummaryCard.swift, 2026-12-09) —

  /**
    How many films, shows and episodes were watched in it, how many a week, and how that compares with the person's
    usual week: the average of the weeks anything was watched in, across the whole history, not every week since the
    first, since history from before recording began is sparse. Counted from the once-a-day entries, as the calendar's
    days and the chart's bars are, and following the All / Films / Shows choice.

    With *Include unfinished* off (the app's switch, 2026-12-10), only what was finished on its day, as the stats page
    counts: a film finished last year and started again today is not today's. The usual week follows it, like with like.
  */
  function historySummary(byDay, start, end, unfinished = true) {
    const inPeriod = [];
    let all = 0;
    const weeks = new Set();
    for (const [key, every] of byDay) {
      const entries = unfinished ? every : every.filter(e => e.finished);
      if (!entries.length) continue;
      const d = day(key);
      all += entries.length;
      weeks.add(weekStart(d).getTime());
      if (d >= start && d < end) inPeriod.push(...entries);
    }
    const films = new Set(inPeriod.filter(e => !e.isSeries).map(e => id(e.item.Id)));
    const episodes = inPeriod.filter(e => e.isSeries);
    const summary = {
      films: films.size,
      shows: new Set(episodes.map(e => id(e.item.SeriesId) || e.item.SeriesName)).size,
      episodes: new Set(episodes.map(e => id(e.item.Id))).size,
      perWeek: null,
      usual: weeks.size ? all / weeks.size : null,
    };
    summary.empty = summary.films === 0 && summary.episodes === 0;
    // A rate over the days of it that have begun: none before the first has.
    const last = new Date(Math.min(addDays(end, -1).getTime(), watchDay(new Date()).getTime()));
    if (last >= start) {
      const daysIn = Math.round((startOfDay(last) - startOfDay(start)) / 86400000) + 1;
      summary.perWeek = inPeriod.length / (daysIn / 7);
    }
    return summary;
  }

  /** "35% more than your usual 3.1 a week", "2.4 times your usual 3.1 a week", "About your usual 3.1 a week". */
  function comparison(summary) {
    if (summary.perWeek == null || !summary.usual) return null;
    const usual = rate.format(summary.usual);
    const ratio = summary.perWeek / summary.usual;
    if (ratio >= 2) return `${rate.format(ratio)} times your usual ${usual} a week`;
    const change = ratio - 1;
    if (Math.abs(change) < 0.05) return `About your usual ${usual} a week`;
    return `${Math.round(Math.abs(change) * 100)}% ${change > 0 ? 'more' : 'less'} than your usual ${usual} a week`;
  }

  const countedWord = filter => ({ all: 'movies and episodes', films: 'movies', tv: 'episodes' })[filter];

  function summaryFigures(summary, filter) {
    const list = [];
    if (filter !== 'tv') list.push({ value: number.format(summary.films), below: summary.films === 1 ? 'Movie' : 'Movies' });
    if (filter !== 'films') {
      list.push({ value: number.format(summary.shows), below: summary.shows === 1 ? 'Show' : 'Shows' });
      list.push({ value: number.format(summary.episodes), below: summary.episodes === 1 ? 'Episode' : 'Episodes' });
    }
    return list;
  }

  /** The card itself, on the page: the stats page's Watched card, with the weekly rate under a second rule. */
  function summaryCard(summary, title, filter) {
    const parts = [h('h2', null, title), h('div', { class: 'rule' }), figures(summaryFigures(summary, filter))];
    if (summary.perWeek != null) {
      const compared = comparison(summary);
      parts.push(h('div', { class: 'rule' }),
        h('p', { class: 'total' }, h('strong', null, rate.format(summary.perWeek)), ` ${countedWord(filter)} a week`),
        compared ? h('p', { class: 'spent' }, compared) : null);
    }
    return h('section', { class: 'hero summary', 'aria-label': title }, parts);
  }

  /**
    The switch under the summary card (HistoryUnfinishedToggle in the app): on, the card counts everything started, as
    the calendar and the chart show it; off, only what was finished, as the stats page counts. Remembered in this
    browser; the picture to share follows it. In from the card's edges by the card's own inset, so it lines up with what
    is written on the card.
  */
  function unfinishedSwitch() {
    const box = h('input', { type: 'checkbox', role: 'switch', checked: includesUnfinished(), onchange: event => {
      write(localStorage, UNFINISHED, event.target.checked ? 'on' : 'off');
      redrawHistory();
    } });
    return h('div', { class: 'unfinished' },
      h('label', { class: 'toggle' }, h('span', null, 'Include unfinished'), box, h('span', { class: 'toggle-track', 'aria-hidden': 'true' })),
      h('p', null, 'Movies and episodes you started but did not finish. Stats counts only finished ones.'));
  }

  /** The Share button at the foot of the calendar and the chart, in the page rather than pinned. */
  function shareWide(make) {
    return h('button', { type: 'button', class: 'share-wide', onclick: () => openPictureShare(make) }, icon('share'), h('span', null, 'Share'));
  }

  // — The picture of a month or a year (HistoryShare.swift) —

  /**
    The summary card with the month's calendar or the chart's bars under it, as on the page, and JellyMold's mark at the
    foot: 420 points wide on black, drawn at three times that. The calendar's posters are fetched first, since a
    picture draws only what it is handed.
  */
  async function historyPicture(summary, title, filter, visual, name) {
    const W = 420;
    const PAD = 20;
    const inner = W - PAD * 2;
    const posters = visual.kind === 'calendar' ? await calendarPosters(visual.month, visual.byDay) : null;

    const build = ctx => {
      const card = summaryCardBlock(ctx, summary, title, filter, PAD, inner);
      const shown = visual.kind === 'calendar'
        ? calendarBlock(ctx, visual.month, visual.byDay, posters, PAD + 14, inner - 28)
        : chartBlock(ctx, visual, PAD + 14, inner - 28);
      const box = {
        height: shown.height + 28,
        draw(top) {
          ctx.fillStyle = white(0.07);
          roundedRect(ctx, PAD, top, inner, shown.height + 28, 22);
          ctx.fill();
          shown.draw(top + 14);
        },
      };
      return stack([card, box], 16);
    };
    const measured = build(pictureCanvas(1, 1, 1).ctx);
    const height = Math.ceil(PAD + measured.height + 16 + 18 + PAD);
    const { canvas, ctx } = pictureCanvas(W, height, 3);
    ctx.fillStyle = '#000';
    ctx.fillRect(0, 0, W, height);
    const body = build(ctx);
    body.draw(PAD);
    await drawMark(ctx, W - PAD, height - PAD - 18, 18, 13, 0.85, 'right');
    return { canvas, name, text: null };
  }

  function summaryCardBlock(ctx, summary, title, filter, x, width) {
    ctx.font = pictureFont(22, 700);
    const parts = [
      textBlock(ctx, wrapText(ctx, title, width - 40, 2), 22, 700, white(1), 'center', x, width),
      { height: 1, draw: top => { ctx.fillStyle = white(0.175); ctx.fillRect(x + width * 0.05, top, width * 0.9, 1); } },
      figuresBlock(ctx, summaryFigures(summary, filter).map(f => ({ value: f.value, label: f.below })), 34, x + 20, width - 40),
    ];
    if (summary.perWeek != null) {
      const compared = comparison(summary);
      ctx.font = pictureFont(20, 400);
      const rateMetrics = metrics(ctx, 20);
      const rateLine = {
        height: rateMetrics.line,
        draw(top) {
          // "**4.2** movies and episodes a week": the figure bold, the words regular, centred together.
          const words = ` ${countedWord(filter)} a week`;
          let size = 20;
          const measure = () => {
            ctx.font = pictureFont(size, 700);
            const a = ctx.measureText(rate.format(summary.perWeek)).width;
            ctx.font = pictureFont(size, 400);
            return [a, ctx.measureText(words).width];
          };
          let [a, b] = measure();
          while (a + b > width - 40 && size > 10) [a, b] = (size -= 1, measure());
          const start = x + (width - a - b) / 2;
          const baseline = top + rateMetrics.ascent;
          ctx.fillStyle = white(1);
          ctx.textAlign = 'left';
          ctx.font = pictureFont(size, 700);
          ctx.fillText(rate.format(summary.perWeek), start, baseline);
          ctx.font = pictureFont(size, 400);
          ctx.fillText(words, start + a, baseline);
        },
      };
      const rest = [rateLine];
      if (compared) {
        ctx.font = pictureFont(15, 400);
        rest.push(textBlock(ctx, [fitText(ctx, compared, width - 40)], 15, 400, white(1), 'center', x, width));
      }
      parts.push({ height: 1, draw: top => { ctx.fillStyle = white(0.175); ctx.fillRect(x + width * 0.05, top, width * 0.9, 1); } });
      parts.push(stack(rest, 6));
    }
    const body = stack(parts, 14);
    return {
      height: body.height + 40,
      draw(top) {
        ctx.save();
        roundedRect(ctx, x, top, width, body.height + 40, 26);
        ctx.clip();
        drawWatchingGround(ctx, x, top, width, body.height + 40);
        ctx.restore();
        body.draw(top + 20);
      },
    };
  }

  /** Each day's posters for the picture of a month, two at most, latest on top. */
  async function calendarPosters(month, byDay) {
    const wanted = [];
    for (const [key, entries] of byDay) {
      const d = day(key);
      if (d.getFullYear() !== month.getFullYear() || d.getMonth() !== month.getMonth()) continue;
      for (const entry of titlesOf(entries).slice(0, 2)) {
        const src = posterUrl(entry.item, 60);
        if (src) wanted.push({ key, src });
      }
    }
    const loaded = await Promise.all(wanted.map(async w => ({ ...w, image: await loadImage(w.src) })));
    const byKey = new Map();
    for (const w of loaded) {
      if (!w.image) continue;
      if (!byKey.has(w.key)) byKey.set(w.key, []);
      byKey.get(w.key).push(w.image);
    }
    for (const list of byKey.values()) list.reverse();   // oldest first, so the latest is drawn last, on top
    return byKey;
  }

  function calendarBlock(ctx, month, byDay, posters, x, width) {
    const grid = gridDays(month);
    const rows = grid.length / 7;
    const gap = 4;
    const cell = (width - gap * 6) / 7;
    const cellHeight = 58;
    ctx.font = pictureFont(17, 600);
    const titleMetrics = metrics(ctx, 17);
    const namesHeight = 14;
    return {
      height: titleMetrics.line + 8 + namesHeight + 8 + rows * cellHeight + (rows - 1) * gap,
      draw(top) {
        ctx.font = pictureFont(17, 600);
        ctx.fillStyle = white(1);
        ctx.textAlign = 'left';
        ctx.fillText(monthName(month), x, top + titleMetrics.ascent);
        let y = top + titleMetrics.line + 8;
        ctx.font = pictureFont(11, 600);
        ctx.fillStyle = 'rgba(235, 235, 245, 0.6)';
        ctx.textAlign = 'center';
        weekdayNames().forEach((n, i) => ctx.fillText(n, x + i * (cell + gap) + cell / 2, y + 11));
        y += namesHeight + 8;
        grid.forEach((date, i) => {
          const cx = x + (i % 7) * (cell + gap);
          const cy = y + Math.floor(i / 7) * (cellHeight + gap);
          const inMonth = date.getMonth() === month.getMonth();
          ctx.save();
          ctx.globalAlpha = inMonth ? 1 : 0.4;
          ctx.fillStyle = white(inMonth ? 0.08 : 0.04);
          roundedRect(ctx, cx, cy, cell, cellHeight, 6);
          ctx.fill();
          ctx.font = pictureFont(10, 400);
          ctx.fillStyle = white(1);
          ctx.textAlign = 'left';
          ctx.fillText(String(date.getDate()), cx + 3, cy + 12);
          const key = dayKey(date);
          const images = inMonth ? posters.get(key) || [] : [];
          const count = inMonth ? (byDay.get(key) || []).length : 0;
          if (images.length) {
            const pw = 20, ph = 30, step = 7;
            const stackWidth = pw + step * (images.length - 1);
            const sx = cx + (cell - stackWidth) / 2;
            const sy = cy + 14 + (cellHeight - 14 - ph) / 2;
            images.forEach((image, j) => {
              ctx.save();
              ctx.shadowColor = 'rgba(0, 0, 0, 0.35)';
              ctx.shadowBlur = 1;
              ctx.shadowOffsetX = 1;
              roundedRect(ctx, sx + j * step, sy, pw, ph, 2);
              ctx.fillStyle = '#222';
              ctx.fill();
              ctx.shadowColor = 'transparent';
              ctx.clip();
              coverImage(ctx, image, sx + j * step, sy, pw, ph);
              ctx.restore();
            });
            if (count > images.length) {
              ctx.font = pictureFont(8, 700);
              const text = String(count);
              const bw = Math.max(11, ctx.measureText(text).width + 6);
              const bx = sx + stackWidth + 5 - bw / 2;
              const by = sy - 4;
              ctx.fillStyle = ACCENT_DARK;
              roundedRect(ctx, bx - bw / 2, by - 5, bw, 10, 5);
              ctx.fill();
              ctx.fillStyle = white(1);
              ctx.textAlign = 'center';
              ctx.fillText(text, bx, by + 3);
            }
          }
          ctx.restore();
        });
        ctx.textAlign = 'left';
      },
    };
  }

  /** An image filling a box, cropped to it, as a poster fills its frame. */
  function coverImage(ctx, image, x, y, w, hgt) {
    const ratio = Math.max(w / image.naturalWidth, hgt / image.naturalHeight);
    const sw = w / ratio;
    const sh = hgt / ratio;
    ctx.drawImage(image, (image.naturalWidth - sw) / 2, (image.naturalHeight - sh) / 2, sw, sh, x, y, w, hgt);
  }

  function chartBlock(ctx, visual, x, width) {
    const height = 220;
    ctx.font = pictureFont(15, 400);
    const captionMetrics = metrics(ctx, 15);
    const layout = chartLayout(visual.bars, visual, width, height);
    return {
      height: captionMetrics.line + 8 + height,
      draw(top) {
        ctx.font = pictureFont(15, 400);
        ctx.fillStyle = 'rgba(235, 235, 245, 0.6)';
        ctx.textAlign = 'left';
        ctx.fillText(visual.caption, x, top + captionMetrics.ascent);
        const oy = top + captionMetrics.line + 8;
        const { plot, y, placed, marks, scale } = layout;
        ctx.strokeStyle = white(0.15);
        ctx.lineWidth = 0.5;
        ctx.font = pictureFont(10, 400);
        ctx.fillStyle = 'rgba(235, 235, 245, 0.6)';
        for (const tick of scale.ticks) {
          ctx.beginPath();
          ctx.moveTo(x + plot.x, oy + y(tick));
          ctx.lineTo(x + plot.x + plot.w, oy + y(tick));
          ctx.stroke();
          ctx.textAlign = 'right';
          ctx.fillText(number.format(tick), x + plot.x - 6, oy + y(tick) + 3.5);
        }
        for (const mark of marks) {
          ctx.beginPath();
          ctx.moveTo(x + mark.at, oy + plot.y);
          ctx.lineTo(x + mark.at, oy + plot.y + plot.h);
          ctx.stroke();
          ctx.textAlign = mark.centred ? 'center' : 'left';
          ctx.fillText(mark.text, x + (mark.centred ? mark.middle : mark.at + 2), oy + plot.y + plot.h + 14);
        }
        ctx.fillStyle = ACCENT_DARK;
        for (const b of placed) {
          const barHeight = plot.y + plot.h - b.top;
          if (barHeight <= 0) continue;
          roundedRect(ctx, x + b.left, oy + b.top, b.width, barHeight, Math.min(2, b.width / 2));
          ctx.fill();
        }
        ctx.textAlign = 'left';
      },
    };
  }

  /** Back to the stats page, from a page a level deeper. */
  function backLink() {
    return h('a', { class: 'back', href: '#' }, icon('back'), self() ? 'Your stats' : `Stats for ${personName()}`);
  }

  // — Routing: the page, and a list or the watch history a level deeper —

  function route() {
    const hash = location.hash.replace(/^#/, '');
    if (hash === 'shows' || hash === 'series') return 'series';   // #series, the Shows page's first address, still opens it
    return ['films', 'history'].includes(hash) ? hash : 'home';
  }

  let lastRoute = 'home';
  function go() {
    if (!state.me) return;
    const next = route();
    if (lastRoute === 'home' && next !== 'home') state.homeScroll = scroller.scrollY;
    lastRoute = next;
    if (next === 'home') home();
    else if (next === 'history') watchHistory();
    else everything(next);
  }

  window.addEventListener('hashchange', () => {
    go();
    main.focus({ preventScroll: true });
  });

  // — Signing in —

  /** Jellyfin's web client's sign-in to this server, in this browser, if it has one. Never another server's. */
  function jellyfinSignIn(serverId) {
    const credentials = readJson(localStorage, 'jellyfin_credentials');
    const servers = (credentials && Array.isArray(credentials.Servers) ? credentials.Servers : [])
      .filter(s => s && s.AccessToken && s.UserId && id(s.Id) === id(serverId));
    servers.sort((a, b) => (b.DateLastAccessed || 0) - (a.DateLastAccessed || 0));
    return servers.length ? servers[0].AccessToken : null;
  }

  /** Whether a token is a sign-in this server still honours; anything other than a refusal is an error. */
  async function tryToken(token, own) {
    try {
      state.me = await ask('Users/Me', { token, own });
      state.token = token;
      state.own = own;
      return true;
    } catch (error) {
      if (error instanceof Refusal && (error.status === 401 || error.status === 403)) return false;
      throw error;
    }
  }

  async function start() {
    try {
      state.server = await ask('System/Info/Public', { anonymous: true });
    } catch (error) {
      show(failure(error, start));
      return;
    }
    document.getElementById('server-name').textContent = state.server.ServerName || 'this server';
    document.getElementById('foot').hidden = false;

    try {
      // This page's own sign-in first: someone signed in here on purpose. Then Jellyfin's web client's.
      const own = readJson(localStorage, OWN_SIGN_IN);
      if (own && own.Token && id(own.ServerId) === id(state.server.Id)) {
        if (await tryToken(own.Token, true)) return enter();
        forget(localStorage, OWN_SIGN_IN);
      }
      const borrowed = jellyfinSignIn(state.server.Id);
      if (borrowed && await tryToken(borrowed, false)) return enter();
    } catch (error) {
      show(failure(error, start));
      return;
    }
    signIn();
  }

  function signIn() {
    state.me = null;
    state.token = null;
    document.getElementById('bar-end').hidden = true;
    document.title = 'Sign in · JellyMold stats';
    const view = document.getElementById('sign-in-template').content.cloneNode(true);
    view.querySelector('[data-server]').textContent = state.server.ServerName || 'this server';
    const form = view.querySelector('form');
    const error = view.querySelector('.form-error');
    const button = view.querySelector('button');
    form.addEventListener('submit', async event => {
      event.preventDefault();
      error.hidden = true;
      const username = form.elements.username.value.trim();
      if (!username) {
        error.textContent = 'Enter your username.';
        error.hidden = false;
        form.elements.username.focus();
        return;
      }
      button.disabled = true;
      try {
        const result = await ask('Users/AuthenticateByName', {
          method: 'POST',
          body: { Username: username, Pw: form.elements.password.value },
          token: null,
          own: true,
        });
        write(localStorage, OWN_SIGN_IN, { Token: result.AccessToken, ServerId: result.ServerId || state.server.Id });
        state.token = result.AccessToken;
        state.own = true;
        state.me = result.User;
        enter();
      } catch (failed) {
        error.textContent = failed instanceof Refusal && failed.status === 401
          ? 'That username and password didn’t work.'
          : 'The server can’t be reached right now. Try again in a moment.';
        error.hidden = false;
        button.disabled = false;
      }
    });
    show(view);
    form.elements.username.focus();
  }

  /** A sign-in the server stopped honouring part-way: back to the form. */
  function signedOut() {
    if (state.own) forget(localStorage, OWN_SIGN_IN);
    reset();
    signIn();
  }

  function reset() {
    state.summaries.clear();
    state.lists.clear();
    state.days = null;
    state.reviews = null;
    state.people = [];
    state.info = null;
  }

  async function signOut() {
    if (state.own) {
      try { await ask('Sessions/Logout', { method: 'POST' }); } catch { /* signed out here either way */ }
      forget(localStorage, OWN_SIGN_IN);
    }
    forget(sessionStorage, PERSON);
    reset();
    history.replaceState(null, '', location.pathname + location.search);
    signIn();
  }

  document.getElementById('sign-out').addEventListener('click', signOut);

  async function enter() {
    reset();
    state.person = id(state.me.Id);
    state.period = rememberedPeriod();
    try {
      state.info = await ask('JellyMold/v1/Info');
    } catch (error) {
      if (error instanceof Refusal && error.status === 401) return signedOut();
      show(failure(error, enter));
      return;
    }

    // An admin can read anyone's: every account on the server (Jellyfin's own list, with its current names), and
    // anyone the plugin recorded whose account has since been deleted. Everyone else reads only their own.
    if (state.info.You && state.info.You.IsAdmin) {
      const [status, users] = await Promise.all([
        ask('JellyMold/v1/Admin/Status').catch(() => null),
        ask('Users').catch(() => null),
      ]);
      const people = new Map();
      for (const p of (status && status.People) || []) people.set(id(p.UserId), p);
      for (const u of users || []) people.set(id(u.Id), { ...people.get(id(u.Id)), UserId: u.Id, Name: u.Name, DeletedAt: null });
      state.people = [...people.values()];
      const chosen = read(sessionStorage, PERSON);
      if (chosen && state.people.some(p => id(p.UserId) === chosen)) state.person = chosen;
    }

    drawBar();
    lastRoute = route();
    go();
  }

  function drawBar() {
    document.getElementById('bar-end').hidden = false;
    const who = document.getElementById('who');
    who.textContent = state.me.Name;
    who.title = state.own ? `Signed in as ${state.me.Name}` : `Signed in as ${state.me.Name}, through Jellyfin`;
    document.getElementById('sign-out').hidden = !state.own;

    const picker = document.getElementById('picker');
    const select = document.getElementById('person');
    const people = state.people.slice();
    if (!people.some(p => id(p.UserId) === id(state.me.Id))) people.push({ UserId: state.me.Id, Name: state.me.Name });
    people.sort((a, b) => {
      if (id(a.UserId) === id(state.me.Id)) return -1;
      if (id(b.UserId) === id(state.me.Id)) return 1;
      return String(a.Name).localeCompare(String(b.Name), undefined, { sensitivity: 'base' });
    });
    picker.hidden = !(state.info.You && state.info.You.IsAdmin) || people.length < 2;
    select.replaceChildren(...people.map(p => h('option', { value: id(p.UserId), selected: id(p.UserId) === state.person },
      id(p.UserId) === id(state.me.Id) ? `${p.Name} (you)` : p.DeletedAt ? `${p.Name} (account deleted)` : p.Name)));
  }

  document.getElementById('person').addEventListener('change', event => {
    state.person = event.target.value;
    write(sessionStorage, PERSON, state.person);
    state.days = null;
    state.reviews = null;
    state.homeScroll = 0;
    if (route() === 'home') home();
    else if (route() === 'history') watchHistory();
    else location.hash = '';
  });

  start();
})();
