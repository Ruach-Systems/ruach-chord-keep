(function (root) {
  'use strict';
  const icon = name => '<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">' + {
    play:'<path d="m9 5 11 7-11 7Z"/>', pause:'<path d="M8 5v14M16 5v14"/>',
    exit:'<path d="M9 4H4v16h5M10 12h10m-5-5 5 5-5 5"/>',
    settings:'<path d="m9 3-.6 2-2 .8-1.8-1L2.4 8.6 4 10v4l-1.6 1.4 2.2 3.8 1.8-1 2 .8.6 2h6l.6-2 2-.8 1.8 1 2.2-3.8L20 14v-4l1.6-1.4-2.2-3.8-1.8 1-2-.8-.6-2Z"/><circle cx="12" cy="12" r="3"/>',
    previous:'<path d="m15 6-6 6 6 6"/>', next:'<path d="m9 6 6 6-6 6"/>'
  }[name] + '</svg>';
  const speeds = [8, 16, 24, 36, 52];
  class PerformanceSession {
    constructor(songs, ids, index = 0) {
      const byId = new Map(songs.map(song => [song.id, song]));
      // Copy only scalar fields the reader needs. Repeated entries can share
      // the immutable text without cloning a large sheet or unknown metadata.
      this.entries = ids.filter(id => byId.has(id)).map(id => {
        const { title, content, transposeSteps, fontSize, twoColumn } = byId.get(id);
        return { song:{ id, title, content, transposeSteps, fontSize, twoColumn }, scroll:0 };
      });
      this.missing = ids.length - this.entries.length;
      this.index = Math.max(0, Math.min(index, this.entries.length - 1));
    }
    get current() { return this.entries[this.index]; }
    move(delta, scroll) {
      const next = this.index + delta;
      if (next < 0 || next >= this.entries.length) return false;
      this.current.scroll = scroll;
      this.index = next; return true;
    }
    patch(fields) {
      const id = this.current.song.id;
      for (const entry of this.entries) if (entry.song.id === id) Object.assign(entry.song, fields);
    }
  }
  function advanceScroll(position, elapsed, speed, maximum) {
    return Math.min(maximum, position + speeds[speed] * Math.min(Math.max(elapsed, 0), 100) / 1000);
  }
  const pedalKeys = { page:['PageUp','PageDown'], vertical:['ArrowUp','ArrowDown'] };
  function directionForKey(key, pedal) {
    if (key === 'ArrowLeft') return -1;
    if (key === 'ArrowRight') return 1;
    const keys = Object.hasOwn(pedalKeys, pedal) && pedalKeys[pedal];
    return keys && key === keys[0] ? -1 : keys && key === keys[1] ? 1 : 0;
  }

  root.ChordPerformance = { PerformanceSession, advanceScroll, directionForKey, create };
  if (typeof module !== 'undefined') module.exports = root.ChordPerformance;

  function create(options) {
    let session = null, panel, sheet, content, settings, play, pending = Promise.resolve();
    let frame = null, previousTime = null, position = 0, exiting = false;
    let speed = 2, pedal = 'off', outputs;
    let countdown = null;
    try {
      const stored = localStorage.getItem('chordkeep.performance.pedal');
      if (Object.hasOwn(pedalKeys, stored)) pedal = stored;
    } catch {}
    const unsavedFields = new Set();
    try { const stored = localStorage.getItem('chordkeep.performance.speed'); if (stored !== null && /^[0-4]$/.test(stored)) speed = Number(stored); } catch {}
    const el = id => panel.querySelector('#perf-' + id);
    const pause = () => {
      if (frame !== null) cancelAnimationFrame(frame);
      if (countdown !== null) {
        clearTimeout(countdown);
        countdown = null;
        el('advance').hidden = true;
      }
      frame = null; previousTime = null;
      if (play) { play.innerHTML = icon('play'); play.title = 'Start auto-scroll'; play.setAttribute('aria-label', 'Start auto-scroll'); play.setAttribute('aria-pressed', 'false'); }
    };
    // Automatic movement is armed by a deliberate Play. Never chain through
    // short songs, wrap the setlist or resume on return from the background.
    function reachedBottom() {
      pause();
      const delay = Number(el('delay').value);
      if (!delay || !options.setlist || session.index + 1 >= session.entries.length || document.hidden) return;
      const banner = el('advance');
      banner.hidden = false;
      play.innerHTML = icon('pause');
      play.title = 'Cancel next song';
      play.setAttribute('aria-label', play.title);
      play.setAttribute('aria-pressed', 'true');
      const update = seconds => {
        el('remaining').textContent = 'Next song in ' + seconds + 's';
        countdown = setTimeout(() => {
          if (!session || exiting || document.hidden || !settings.hidden) { pause(); return; }
          if (seconds > 1) update(seconds - 1);
          else navigate(1);
        }, 1000);
      };
      update(delay);
    }
    function tick(time) {
      const max = Math.max(0, sheet.scrollHeight - sheet.clientHeight);
      if (previousTime !== null) {
        position = advanceScroll(position, time - previousTime, speed, max);
        sheet.scrollTop = position;
      }
      previousTime = time;
      if (position >= max) { reachedBottom(); return; }
      frame = requestAnimationFrame(tick);
    }
    function toggle() {
      if (frame !== null || countdown !== null) { pause(); return; }
      if (sheet.scrollHeight <= sheet.clientHeight + sheet.scrollTop + 1) return;
      position = sheet.scrollTop; previousTime = null;
      play.innerHTML = icon('pause'); play.title = 'Pause auto-scroll'; play.setAttribute('aria-label', 'Pause auto-scroll'); play.setAttribute('aria-pressed', 'true');
      frame = requestAnimationFrame(tick);
    }
    function render() {
      const song = session.current.song;
      const fontSize = Math.max(10, Math.min(24, parseInt(song.fontSize || options.fontSize, 10) || 14));
      el('title').textContent = song.title;
      el('context').textContent = options.setlist
        ? `${session.index + 1} / ${session.entries.length} · ${options.setlist.name}${session.entries[session.index + 1] ? ' · Next: ' + session.entries[session.index + 1].song.title : ' · Last song'}`
        : '';
      el('context').hidden = !options.setlist;
      content.innerHTML = options.render(song.content, song.transposeSteps || 0);
      content.style.fontSize = fontSize + 'px';
      content.style.lineHeight = '1.6';
      content.classList.toggle('two-column', song.twoColumn === true);
      el('previous').disabled = session.index === 0;
      el('next').disabled = session.index === session.entries.length - 1;
      el('transpose').value = song.transposeSteps || 0;
      el('font').value = fontSize;
      el('columns').checked = song.twoColumn === true;
      sheet.scrollTop = session.current.scroll;
      outputs.render();
    }
    function setSettingsOpen(open) {
      settings.hidden = !open;
      sheet.inert = open;
      el('display').setAttribute('aria-expanded', String(open));
    }
    function navigate(delta) {
      pause();
      if (session.move(delta, sheet.scrollTop)) { setSettingsOpen(false); render(); }
    }
    function patch(fields) {
      session.current.scroll = sheet.scrollTop;
      session.patch(fields); render();
      const id = session.current.song.id;
      el('notice').textContent = 'Saving display settings…';
      pending = pending.then(async () => {
        try {
          const saved = await NativeBridge.savePerformanceDisplay(id, fields);
          for (const field of Object.keys(fields)) unsavedFields.delete(id + ':' + field);
          el('notice').textContent = saved ? 'Display settings saved on this device.' : 'This song was removed from the library. Adjustments apply only to this performance.';
        } catch {
          for (const field of Object.keys(fields)) unsavedFields.add(id + ':' + field);
          el('notice').textContent = 'Could not save display settings. Adjust them again to retry; this performance is unchanged.';
        }
      });
    }
    async function exit() {
      if (exiting || !session) return;
      exiting = true; pause();
      panel.inert = true;
      await Promise.all([pending, outputs.dispose()]);
      const id = session.current.song.id;
      const scroll = sheet.scrollTop;
      // Unblock snapshot delivery only after the session's last patch is durable.
      session = null;
      document.removeEventListener('keydown', keydown, true);
      document.removeEventListener('visibilitychange', visibility);
      window.removeEventListener('blur', pause);
      window.removeEventListener('performance-suspend', suspend);
      panel.remove(); options.background.inert = false;
      document.body.classList.remove('performance-active');
      try { await NativeBridge.setPerformanceActive(false); }
      catch { NativeBridge.showToast('Latest library could not be displayed. Refresh the library to retry.', 'error'); }
      options.exit(id, scroll);
      if (unsavedFields.size) NativeBridge.showToast('Some performance display settings could not be saved. Your song content was not changed.', 'error');
    }
    function back() {
      if (!session) return false;
      if (!settings.hidden) { setSettingsOpen(false); el('display').focus(); }
      else void exit();
      return true;
    }
    function keydown(event) {
      if (!session || exiting) return;
      if (event.key === 'Escape') { event.preventDefault(); event.stopImmediatePropagation(); back(); return; }
      if (event.key === 'Tab') {
        const focusScope = settings.hidden ? panel : settings;
        const controls = [...focusScope.querySelectorAll('button:not(:disabled),input,select,[tabindex="0"]')].filter(x => !x.closest('[hidden]') && x.getClientRects().length);
        const first = controls[0], last = controls[controls.length - 1];
        if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
        if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
        return;
      }
      if (!settings.hidden || event.altKey || event.metaKey || event.ctrlKey || event.shiftKey ||
          event.isComposing || event.target.closest('input,select,textarea,[contenteditable]')) return;
      const direction = directionForKey(event.key, pedal);
      if ((direction && options.setlist) || (event.key === ' ' && !event.target.closest('button'))) {
        event.preventDefault();
        event.stopImmediatePropagation();
        if (event.repeat) return;
        if (direction) navigate(direction);
        else toggle();
      } else if (['ArrowUp','ArrowDown','PageUp','PageDown','Home','End'].includes(event.key)) pause();
    }
    function suspend() {
      pause();
      void outputs.suspend();
    }
    function visibility() { if (document.hidden) suspend(); }
    function showLiveControls(live) {
      el('sheet-options').hidden = live;
      el('live-options').hidden = !live;
      el('show-sheet').setAttribute('aria-pressed', String(!live));
      el('show-live').setAttribute('aria-pressed', String(live));
    }
    return {
      get active() { return !!session; }, back,
      async start(next) {
        await NativeBridge.setPerformanceActive(true);
        session = next;
        panel = document.createElement('section');
        panel.className = 'performance-view'; panel.setAttribute('role', 'dialog');
        panel.setAttribute('aria-modal', 'true'); panel.setAttribute('aria-labelledby', 'perf-title');
        panel.innerHTML = `<header class="performance-heading"><span id="perf-casting" hidden>Second screen on</span><h2 id="perf-title"></h2><p id="perf-context"></p></header>
          <div id="perf-sheet" class="performance-sheet" tabindex="0" aria-label="Performance chord sheet"><pre id="perf-content" class="song-content"></pre></div>
          <div id="perf-advance" hidden><span id="perf-remaining" role="status"></span><button type="button" id="perf-cancel">Cancel</button></div>
          <div id="perf-settings-backdrop" class="performance-settings-backdrop" aria-hidden="true"></div>
          <section id="perf-settings" class="performance-settings" role="dialog" aria-modal="true" aria-label="Display settings" hidden>
            <header class="performance-settings-heading"><h3>Display settings</h3><button id="perf-close-settings" type="button" aria-label="Close display settings" title="Close display settings">×</button></header>
            <div id="perf-sections" role="group" aria-label="Settings section">
              <button type="button" id="perf-show-sheet" aria-controls="perf-sheet-options" aria-pressed="true">Sheet</button>
              <button type="button" id="perf-show-live" aria-controls="perf-live-options" aria-pressed="false">Live controls</button>
            </div>
            <div id="perf-sheet-options" class="performance-options">
            <div class="performance-setting-row"><label for="perf-transpose">Transpose</label><div class="performance-transpose-controls"><select id="perf-transpose" aria-label="Transpose">${Array.from({length:23}, (_, i) => `<option value="${i-11}">${i-11 > 0 ? '+' : ''}${i-11}</option>`).join('')}</select><button id="perf-reset" type="button" aria-label="Reset transpose" title="Reset transpose"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 10a9 9 0 1 1 1 8M3 4v6h6"/></svg></button></div></div>
            <label>Font size <select id="perf-font">${Array.from({length:8}, (_, i) => `<option>${10+i*2}</option>`).join('')}</select></label>
            <label class="performance-columns"><span>Two columns</span><input id="perf-columns" type="checkbox" role="switch"><span class="performance-switch" aria-hidden="true"></span></label>
            <label>Scroll speed <select id="perf-speed">${['Very slow','Slow','Medium','Fast','Very fast'].map((s,i) => `<option value="${i}">${s}</option>`).join('')}</select></label>
            <p id="perf-notice" role="status">Changes saved automatically.</p>
            </div>
            <div id="perf-live-options" class="performance-options" hidden>
              <label>Pedal keys
                <select id="perf-pedal" aria-describedby="perf-pedal-help">
                  <option value="off">Left / Right</option><option value="page">Page Up / Down</option><option value="vertical">Up / Down</option>
                </select>
              </label>
              <p id="perf-pedal-help">Choose the keys your pedal sends for previous and next song. Left and right arrows always work.</p>
              <label>After scrolling
                <select id="perf-delay" aria-describedby="perf-delay-help">
                  <option value="0">Stop</option><option value="3">Next in 3s</option><option value="5">Next in 5s</option><option value="10">Next in 10s</option>
                </select>
              </label>
              <p id="perf-delay-help">Applies to this set only. The next song opens paused.</p>
              <label class="performance-columns"><span>Full screen</span><input id="perf-fullscreen" type="checkbox" role="switch"><span class="performance-switch" aria-hidden="true"></span></label>
              <label class="performance-columns"><span>Second screen</span><input id="perf-output" type="checkbox" role="switch" aria-describedby="perf-output-help"><span class="performance-switch" aria-hidden="true"></span></label>
              <p id="perf-output-help">Show the current title and sheet on a connected display.</p>
              <p id="perf-screen-status" role="status"></p>
            </div>
          </section>
          <nav class="performance-controls" aria-label="Performance controls">
            <button id="perf-exit" type="button" aria-label="Exit performance" title="Exit performance">${icon('exit')}</button>
            <button id="perf-previous" type="button" aria-label="Previous song" title="Previous song">${icon('previous')}</button>
            <button id="perf-play" type="button" aria-label="Start auto-scroll" title="Start auto-scroll" aria-pressed="false">${icon('play')}</button>
            <button id="perf-next" type="button" aria-label="Next song" title="Next song">${icon('next')}</button>
            <button id="perf-display" type="button" aria-label="Display settings" title="Display settings" aria-expanded="false" aria-controls="perf-settings">${icon('settings')}</button>
          </nav>`;
        options.background.inert = true; options.background.after(panel);
        document.body.classList.add('performance-active');
        sheet = el('sheet'); content = el('content'); settings = el('settings'); play = el('play');
        el('previous').hidden = el('next').hidden = !options.setlist;
        outputs = ReaderOutput.bind({ panel, sheet, content, el });
        el('show-sheet').onclick = () => showLiveControls(false);
        el('show-live').onclick = () => showLiveControls(true);
        el('cancel').onclick = () => { pause(); sheet.focus(); };
        for (const key of ['pedal', 'delay']) {
          el(key).parentElement.hidden = !options.setlist;
          el(key + '-help').hidden = !options.setlist;
        }
        el('output-help').hidden = !NativeBridge.isNative;
        el('sections').hidden = !options.setlist && !NativeBridge.isNative && !document.fullscreenEnabled;
        el('pedal').value = pedal;
        el('pedal').onchange = e => {
          pedal = e.target.value;
          try { localStorage.setItem('chordkeep.performance.pedal', pedal); } catch {}
        };
        el('exit').onclick = exit; play.onclick = toggle;
        el('previous').onclick = () => navigate(-1); el('next').onclick = () => navigate(1);
        el('display').onclick = () => {
          pause(); setSettingsOpen(settings.hidden);
          if (!settings.hidden) { settings.scrollTop = 0; el('close-settings').focus(); }
        };
        el('close-settings').onclick = back;
        el('settings-backdrop').onclick = back;
        el('transpose').onchange = e => patch({transposeSteps:Number(e.target.value)});
        el('reset').onclick = () => patch({transposeSteps:0});
        el('font').onchange = e => patch({fontSize:Number(e.target.value)});
        el('columns').onchange = e => patch({twoColumn:e.target.checked});
        el('speed').value = speed;
        el('speed').onchange = e => { speed = Number(e.target.value); try { localStorage.setItem('chordkeep.performance.speed', String(speed)); } catch {} };
        sheet.addEventListener('wheel', pause, {passive:true});
        let touch = null;
        sheet.addEventListener('pointerdown', pause, {passive:true});
        sheet.addEventListener('touchstart', e => { pause(); touch = e.touches.length === 1 ? {x:e.touches[0].clientX,y:e.touches[0].clientY} : null; }, {passive:true});
        sheet.addEventListener('touchcancel', () => { touch = null; });
        sheet.addEventListener('touchend', e => {
          if (!touch || !options.setlist || !e.changedTouches.length) return;
          const dx = e.changedTouches[0].clientX-touch.x, dy = e.changedTouches[0].clientY-touch.y;
          touch = null;
          if (Math.abs(dx) > 80 && Math.abs(dx) > Math.abs(dy)*1.5) navigate(dx < 0 ? 1 : -1);
        }, {passive:true});
        document.addEventListener('keydown', keydown, true);
        document.addEventListener('visibilitychange', visibility);
        window.addEventListener('blur', pause);
        window.addEventListener('performance-suspend', suspend);
        render(); sheet.focus();
      }
    };
  }
})(typeof window === 'undefined' ? globalThis : window);
