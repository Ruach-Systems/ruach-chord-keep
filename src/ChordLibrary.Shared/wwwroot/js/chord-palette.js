(function () {
  'use strict';

  /**
   * Insert a character at the current cursor position in a textarea
   */
  function insertCharAtCursor(textarea, char) {
    const start = textarea.selectionStart;
    const end = textarea.selectionEnd;
    if (document.activeElement !== textarea) textarea.focus({ preventScroll: true });
    if (typeof document.execCommand === 'function' && document.execCommand('insertText', false, char)) return;
    textarea.setRangeText(char, start, end, 'end');
    textarea.selectionStart = textarea.selectionEnd = start + char.length;
    textarea.dispatchEvent(new Event('input', { bubbles: true }));
  }

  function insertPairAtCursor(textarea, pair) {
    const start = textarea.selectionStart;
    const end = textarea.selectionEnd;
    const selectedText = textarea.value.substring(start, end);
    const open = pair.charAt(0);
    const close = pair.charAt(pair.length - 1);
    if (document.activeElement !== textarea) textarea.focus({ preventScroll: true });
    if (!(typeof document.execCommand === 'function' && document.execCommand('insertText', false, open + selectedText + close)))
      textarea.setRangeText(open + selectedText + close, start, end, 'end');
    const caretPosition = start + open.length + selectedText.length;
    textarea.selectionStart = textarea.selectionEnd = caretPosition;
    textarea.dispatchEvent(new Event('input', { bubbles: true }));
  }

  // ================================================
  // Event Listeners
  // ================================================

  function initChordPalette(host, editor, insert) {
    const forms = [['Major', ''], ['Minor', 'm'], ['Major 7', 'maj7'], ['Minor 7', 'm7'],
      ['Dominant 7', '7'], ['Diminished', 'dim'], ['Augmented', 'aug'], ['Sus 2', 'sus2'],
      ['Sus 4', 'sus4'], ['Major 6', '6'], ['Minor 6', 'm6'], ['Add 9', 'add9'],
      ['Diminished 7', 'dim7'], ['Half-dim 7', 'm7b5']];
    const roots = ['A', 'A#', 'B', 'C', 'C#', 'D', 'D#', 'E', 'F', 'F#', 'G', 'G#'];
    host.innerHTML = `<button class="chord-palette-toggle" type="button" aria-expanded="true" aria-controls="${host.id}-body" aria-label="Minimize chord palette" title="Minimize chord palette">
      <span>Chords</span><svg viewBox="0 0 24 24" aria-hidden="true"><path d="m9 5 7 7-7 7"></path></svg></button>
      <div class="chord-palette-body" id="${host.id}-body"><label class="sr-only" for="${host.id}-form">Chord form</label>
      <select class="chord-palette-form" id="${host.id}-form">${forms.map(([name, suffix]) => `<option value="${suffix}">${name}</option>`).join('')}</select>
      <div class="chord-palette-grid" role="group" aria-label="Insert chord">${roots.map(root => `<button class="chord-palette-key" type="button" data-root="${root}"><span>${root}</span><small></small></button>`).join('')}</div>
      <span class="chord-palette-hint" aria-hidden="true">Adds | · 4 counts</span></div>`;
    const selector = host.querySelector('select');
    const toggle = host.querySelector('.chord-palette-toggle');
    toggle.addEventListener('click', () => {
      const minimized = host.classList.toggle('is-minimized');
      host.parentElement.classList.toggle('has-minimized-chords', minimized);
      host.querySelector('.chord-palette-body').hidden = minimized;
      toggle.setAttribute('aria-expanded', String(!minimized));
      toggle.setAttribute('aria-label', minimized ? 'Show chord palette' : 'Minimize chord palette');
      toggle.title = minimized ? 'Show chord palette' : 'Minimize chord palette';
    });
    const buttons = [...host.querySelectorAll('button[data-root]')];
    const updateLabels = () => buttons.forEach(button => {
      const chord = button.dataset.root + selector.value;
      button.querySelector('small').textContent = selector.value;
      button.setAttribute('aria-label', `Insert ${chord} followed by a bar (4 counts)`);
      button.title = chord + '|';
    });
    selector.addEventListener('change', updateLabels);
    selector.closest('form')?.addEventListener('reset', () => queueMicrotask(updateLabels));
    updateLabels();

    // Keep the contenteditable caret while the native form selector owns focus.
    // Textareas retain their selectionStart/End when controls take focus.
    let savedRange = null;
    const captureRange = () => {
      if (!editor.isContentEditable) return;
      const selection = window.getSelection();
      if (selection?.rangeCount && editor.contains(selection.getRangeAt(0).commonAncestorContainer))
        savedRange = selection.getRangeAt(0).cloneRange();
    };
    document.addEventListener('selectionchange', captureRange);
    editor.addEventListener('input', captureRange);
    host.addEventListener('pointerdown', event => {
      captureRange();
      if (event.target.closest('button') && event.isPrimary && document.activeElement === editor)
        event.preventDefault(); // Keep the mobile keyboard, selection and Caps Lock state.
    });
    host.addEventListener('click', event => {
      const button = event.target.closest('button[data-root]');
      if (!button) return;
      if (editor.isContentEditable) {
        editor.focus({ preventScroll: true });
        const selection = window.getSelection();
        const range = savedRange && editor.contains(savedRange.commonAncestorContainer) ? savedRange.cloneRange() : document.createRange();
        if (!savedRange || !editor.contains(savedRange.commonAncestorContainer)) {
          range.selectNodeContents(editor);
          range.collapse(false);
        }
        selection.removeAllRanges();
        selection.addRange(range);
      }
      insert(button.dataset.root + selector.value + '|');
      captureRange();
    });
  }

  function initChordPaletteViewport() {
    const palettes = ['inline', 'legacy', 'song'].map(mode => document.getElementById(mode + '-chord-palette'));
    let queued = false;
    const update = () => {
      queued = false;
      const viewport = window.visualViewport;
      const height = viewport?.height ?? window.innerHeight;
      const bottom = (viewport?.offsetTop ?? 0) + height;
      const compact = window.innerWidth < 768 && height <= 480;
      if (document.documentElement.classList.contains('compact-chord-viewport') !== compact)
        document.documentElement.classList.toggle('compact-chord-viewport', compact);
      for (const palette of palettes) {
        if (window.innerWidth >= 768 || !palette.getClientRects().length) {
          for (const name of ['--palette-viewport-space', '--palette-top'])
            if (palette.style.getPropertyValue(name)) palette.style.removeProperty(name);
          for (const name of ['has-compact-viewport', 'has-short-viewport'])
            if (palette.classList.contains(name)) palette.classList.remove(name);
          continue;
        }
        // VisualViewport can shrink for the IME even when the layout viewport does not.
        const parent = palette.parentElement.getBoundingClientRect();
        const form = palette.closest('form')?.getBoundingClientRect();
        const footer = palette.closest('form')?.querySelector('.song-modal-actions')?.getBoundingClientRect();
        const top = Math.max(parent.top + (palette.id === 'inline-chord-palette' ? 48 : 8), viewport?.offsetTop ?? 0, form?.top ?? 0);
        const offset = Math.round(top - parent.top) + 'px';
        if (palette.style.getPropertyValue('--palette-top') !== offset) palette.style.setProperty('--palette-top', offset);
        const available = Math.max(0, Math.floor(Math.min(bottom, parent.bottom, form?.bottom ?? bottom, footer?.top ?? bottom) - top - 8));
        const value = available + 'px';
        if (palette.style.getPropertyValue('--palette-viewport-space') !== value)
          palette.style.setProperty('--palette-viewport-space', value);
        for (const [name, active] of [['has-compact-viewport', height <= 480 || available < 240], ['has-short-viewport', available < 148]])
          if (palette.classList.contains(name) !== active) palette.classList.toggle(name, active);
      }
    };
    const schedule = () => { if (!queued) { queued = true; requestAnimationFrame(update); } };
    window.addEventListener('resize', schedule, { passive: true });
    window.visualViewport?.addEventListener('resize', schedule, { passive: true });
    window.visualViewport?.addEventListener('scroll', schedule, { passive: true });
    document.addEventListener('scroll', event => {
      if (event.target instanceof Element && palettes.some(palette => event.target.contains(palette))) schedule();
    }, { capture: true, passive: true });
    document.addEventListener('animationend', event => {
      if (event.target instanceof Element && palettes.some(palette => event.target.contains(palette))) schedule();
    });
    if (typeof ResizeObserver !== 'undefined') {
      const observer = new ResizeObserver(schedule);
      palettes.forEach(palette => observer.observe(palette.parentElement));
    }
    schedule();
  }

  window.ChordPalette = Object.freeze({
    initChordPalette, initChordPaletteViewport, insertCharAtCursor, insertPairAtCursor
  });
})();
