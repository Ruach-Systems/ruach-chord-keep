// Secondary displays are opt-in for each performance. Send only the current
// rendered sheet. Coalesce scroll events and never queue a backlog of frames.
(function () {
  'use strict';

  function bind({ panel, sheet, content, el }) {
    const full = el('fullscreen'), output = el('output'), status = el('screen-status');
    const native = NativeBridge.isNative;
    full.parentElement.hidden = !native && !document.fullscreenEnabled;
    output.parentElement.hidden = !native;
    let generation = 0, scrollTimer, sending = false, dirty = false, closing = false;
    let writes = Promise.resolve(), fullOperation = Promise.resolve();

    function setStatus(text, active = false) {
      status.textContent = text;
      el('casting').hidden = !active;
    }

    async function fullscreen(enabled) {
      if (native) return NativeBridge.setReaderFullscreen(enabled);
      if (enabled) await panel.requestFullscreen();
      else if (document.fullscreenElement === panel) await document.exitFullscreen();
      return true;
    }
    const reflectFullscreen = () => { full.checked = document.fullscreenElement === panel; };
    if (!native) document.addEventListener('fullscreenchange', reflectFullscreen);
    full.onchange = () => {
      full.disabled = true;
      const enabled = full.checked;
      fullOperation = fullscreen(enabled).catch(() => false).then(ok => {
        full.disabled = false;
        if (!ok) {
          full.checked = !enabled;
          setStatus('Full screen is unavailable. Check your display settings.', output.checked);
        } else if (!output.checked) setStatus('');
      });
    };

    const progress = () => Math.max(0, Math.min(1, sheet.scrollTop / Math.max(1, sheet.scrollHeight - sheet.clientHeight)));
    function disconnect(message) {
      const version = ++generation;
      clearTimeout(scrollTimer);
      scrollTimer = null;
      dirty = false;
      closing = true;
      output.checked = false;
      output.disabled = true;
      setStatus('Turning off the second screen…', true);
      writes = writes.then(() => NativeBridge.showReaderOutput(null, false)).catch(() => false).then(ok => {
        if (generation !== version) return;
        output.disabled = false;
        closing = !ok;
        if (ok) setStatus(message);
        else {
          // Keep ordinary song updates blocked while allowing a manual retry.
          output.checked = true;
          const warning = 'Could not confirm the second screen is off. Turn it off again or disconnect the display.';
          setStatus(warning, true);
          NativeBridge.showToast?.(warning, 'error');
        }
      });
      return writes;
    }

    function sendFrame(opening) {
      if (!output.checked || closing) return;
      const version = ++generation;
      writes = writes.then(async () => {
        if (generation !== version) return;
        const frame = { title:el('title').textContent, text:content.textContent,
          fontSize:parseInt(content.style.fontSize, 10), progress:progress() };
        let ok = false;
        try { ok = await NativeBridge.showReaderOutput(frame, opening); } catch {}
        if (generation !== version) return;
        if (ok) setStatus('Showing the current song on the second screen.', true);
        else disconnect('No second screen available. Connect one extended display and try again.');
      });
    }
    output.onchange = () => {
      if (!output.checked) { disconnect('Second screen off.'); return; }
      setStatus('Connecting to the second screen…');
      sendFrame(true);
    };

    function scroll() {
      if (!output.checked || closing) return;
      dirty = true;
      if (scrollTimer || sending) return;
      scrollTimer = setTimeout(async () => {
        scrollTimer = null;
        const version = generation;
        sending = true;
        await writes;
        if (output.checked && version === generation) {
          dirty = false;
          let ok = false;
          try { ok = await NativeBridge.scrollReaderOutput(progress()); } catch {}
          if (!ok && version === generation) disconnect('Second screen disconnected.');
        }
        sending = false;
        if (dirty) scroll();
      }, 80);
    }
    sheet.addEventListener('scroll', scroll, {passive:true});
    window.addEventListener('resize', scroll);

    async function suspend() {
      const released = output.checked ? disconnect('Second screen off.') : writes;
      if (full.checked || full.disabled) {
        full.checked = false;
        full.disabled = true;
        fullOperation = fullOperation.then(() => fullscreen(false)).catch(() => false);
        await fullOperation;
        full.checked = false;
        full.disabled = false;
      }
      await released;
    }
    async function dispose() {
      window.removeEventListener('resize', scroll);
      sheet.removeEventListener('scroll', scroll);
      document.removeEventListener('fullscreenchange', reflectFullscreen);
      await suspend();
    }
    return { render: () => sendFrame(false), suspend, dispose };
  }

  window.ReaderOutput = { bind };
})();
