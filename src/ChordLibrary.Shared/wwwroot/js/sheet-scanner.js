(function () {
  'use strict';
  const el = id => document.getElementById('scan-' + id);
  let dialog, destination, id, original, lines, pendingAction;
  let accepting = false, serial = 0;
  function message(text = '') {
    el('status').textContent = text;
    el('status').hidden = !text;
    if (text && dialog.open) el('status').scrollIntoView({ block: 'center' });
  }

  function resetPage() {
    resetDashboard();
    if (id) NativeBridge.cancelHandwriting(id).catch(() => {});
    id = null;
    original = '';
    lines = [];
    accepting = false;
    pendingAction = null;
    el('preview').removeAttribute('src');
    el('picture').classList.remove('zoomed');
    el('picture').scrollTo(0,0);
    el('flags').scrollLeft = 0;
    el('zoom').textContent = 'Zoom in';
    el('zoom').setAttribute('aria-pressed','false');
    el('editor').value = '';
    el('editor').readOnly = false;
    el('flags').replaceChildren();
    el('learn').checked = false;
    el('band').hidden = el('review').hidden = el('footer').hidden = true;
    el('start').hidden = false;
    el('accept').disabled = el('retake').disabled = el('close').disabled = false;
    message();
  }
  function reset() {
    if (!dialog?.open) return;
    resetPage();
    el('writer').value = '';
    el('personal').checked = false;
    el('profile').hidden = true;
    dialog.close();
  }
  function confirmAction(name, warning, action) {
    if (pendingAction === name) {
      pendingAction = null;
      action();
    } else {
      pendingAction = name;
      message(warning);
    }
  }
  function discard(name, action) {
    if (accepting) return;
    if (original && original !== el('editor').value)
      confirmAction(name, 'Your corrections have not been used. Repeat this action to discard them.', action);
    else action();
  }
  function back() {
    if (!dialog?.open) return false;
    if (!el('dashboard').hidden) return leaveDashboard();
    discard('close', reset);
    return true;
  }
  function writer() {
    if (!el('personal').checked || SyncService.isSignedIn()) return null;
    const value = el('writer').value.trim();
    if (!value) {
      message('Enter a local writer name or turn off personal examples.');
      el('writer').focus();
    }
    return value;
  }

  function setWriterBusy(busy) {
    for (const field of ['dashboard-open','clear','writer','personal','camera','image'])
      el(field).disabled = busy;
  }

  function resetDashboard() {
    serial++;
    el('dashboard').replaceChildren();
    el('dashboard').hidden = el('dashboard-back').hidden = true;
    setWriterBusy(false);
  }

  function leaveDashboard() {
    resetDashboard();
    el('title').textContent = 'Scan a chord sheet';
    el('start').hidden = false;
    message();
    el('dashboard-open').focus();
    return true;
  }

  async function showDashboard() {
    const name = writer();
    if (name === '' || id || !el('personal').checked) return;
    pendingAction = null;
    const request = ++serial;
    el('start').hidden = true;
    el('dashboard-back').hidden = el('dashboard').hidden = false;
    el('title').textContent = 'Learning dashboard';
    dialog.scrollTop = 0;
    el('dashboard-back').focus({ preventScroll:true });
    message('Loading local examples…');
    try {
      const data = await NativeBridge.handwritingDashboard(name);
      if (request !== serial || !dialog.open) return;
      message();
      LearningDashboard.render(el('dashboard'),data,name);
      dialog.scrollTop = 0;
    } catch {
      if (request !== serial) return;
      leaveDashboard();
      message('Could not open your learning dashboard. Try again.');
    }
  }

  function focusLine(index) {
    const row = lines[index], editor = el('editor');
    if (!row) return;
    const band = el('band');
    const image = el('preview');
    const y = row.top*image.height/10000;
    band.style.top = y + 'px';
    band.style.height = Math.max(3, row.height*image.height/10000) + 'px';
    band.hidden = false;
    el('picture').scrollTop = y - el('picture').clientHeight/3;
    const parts = editor.value.split('\n');
    if (parts.length !== lines.length) return;
    const start = parts.slice(0,index).reduce((n,line)=>n+line.length+1,0);
    editor.focus();
    editor.setSelectionRange(start,start+parts[index].length);
    editor.scrollTop = Math.max(0,index-1)*parseFloat(getComputedStyle(editor).lineHeight);
  }

  function review(result) {
    lines = result.lines;
    original = lines.map(row=>row.text).join('\n');
    el('editor').value = original;
    el('editor').setSelectionRange(0,0);
    el('editor').scrollTop = el('editor').scrollLeft = 0;
    el('preview').src = 'data:image/jpeg;base64,' + result.image;
    el('count').textContent = lines.length + (lines.length === 1 ? ' line' : ' lines');
    const flags = el('flags');
    lines.forEach((row,index)=>{
      if (!row.review) return;
      const button = document.createElement('button');
      button.className = 'btn btn-secondary';
      button.type = 'button';
      button.textContent = (row.personalized ? 'Personal' : 'Check') + ' · ' + (index+1);
      button.setAttribute('aria-label',(row.personalized ? 'Personal suggestion on line ' : 'Check line ') + (index+1));
      button.onclick = () => focusLine(index);
      flags.append(button);
    });
    el('learn-label').hidden = el('learn-note').hidden = !el('personal').checked;
    el('accept').textContent = destination.value ? 'Append text' : 'Use text';
    el('review').hidden = el('footer').hidden = false;
    el('title').textContent = 'Review handwriting';
    dialog.scrollTop = 0;
    message();
    el('zoom').focus({preventScroll:true});
  }

  async function start(camera) {
    if (!dialog.open || id) return;
    const name = writer();
    if (name === '') return;
    const current = id = String(++serial);
    pendingAction = null;
    el('start').hidden = true;
    message('Reading on this device…');
    try {
      const result = await NativeBridge.scanHandwriting(current,camera,el('personal').checked,name);
      if (!dialog.open || id !== current) return;
      if (result) review(result);
      else resetPage();
    } catch (error) {
      if (id !== current) return;
      resetPage();
      message(error.message || 'Could not read this sheet. Try a closer picture.');
    }
  }

  async function accept() {
    const current = id, text = el('editor').value;
    if (!current || accepting || !text.trim()) { message('Enter some text first.'); return; }
    const before = destination.value;
    const next = before + (before && !before.endsWith('\n') ? '\n' : '') + text;
    if (next.length > 1000000) { message('This song would be too long. Use a smaller section.'); return; }
    accepting = true;
    el('editor').readOnly = true;
    el('accept').disabled = el('retake').disabled = el('close').disabled = true;
    const personal = el('personal').checked;
    const learn = personal && el('learn').checked && text !== original;
    try {
      const count = await NativeBridge.acceptHandwriting(current, personal ? text : null, learn);
      if (id !== current || !dialog.open) return;
      reset();
      destination.value = next;
      destination.dispatchEvent(new Event('input',{bubbles:true}));
      destination.focus();
      destination.setSelectionRange(next.length,next.length);
      const note = count === null ? 'Text added. Review counts could not be saved.' : !learn ? 'Text added to your draft.' : count > 0 ?
        'Text added. Personal examples updated.' : 'Text added. No matching corrections to remember.';
      NativeBridge.showToast(note, 'info');
    } catch {
      if (id === current) message(learn ? 'Could not remember changes. Uncheck Remember and retry.' :
        'Could not apply the review. Copy your edits before closing.');
    } finally {
      if (id === current) {
        accepting = false;
        el('accept').disabled = el('retake').disabled = el('close').disabled = false;
      }
      if (id === current || !id) el('editor').readOnly = false;
    }
  }

  function bind(editor) {
    destination = editor;
    dialog = document.getElementById('sheet-scan');
    const button = document.getElementById('btn-scan-sheet');
    if (!button.classList.contains('hidden'))
      document.getElementById('song-import-hint').textContent = 'Choose a file or scan a sheet or QR code.';
    button.onclick = () => {
      resetPage();
      el('title').textContent = 'Scan a chord sheet';
      el('writer-label').hidden = SyncService.isSignedIn();
      el('scope').textContent = SyncService.isSignedIn() ? 'Only for this account on this device.' :
        'Anyone using this name shares its examples and history.';
      dialog.showModal();
      el('camera').focus();
    };
    el('camera').onclick = () => start(true);
    el('image').onclick = () => start(false);
    dialog.oncancel = event => { event.preventDefault(); back(); };
    el('close').onclick = () => discard('close', reset);
    el('dashboard-open').onclick = showDashboard;
    el('dashboard-back').onclick = leaveDashboard;
    el('retake').onclick = () => discard('retake', () => {
      resetPage();
      el('title').textContent = 'Scan a chord sheet';
      el('camera').focus();
    });
    el('accept').onclick = accept;
    el('zoom').onclick = () => {
      const zoom = el('picture').classList.toggle('zoomed');
      el('zoom').textContent = zoom ? 'Zoom out' : 'Zoom in';
      el('zoom').setAttribute('aria-pressed',String(zoom));
      el('band').hidden = true;
    };
    el('editor').oninput = () => {
      pendingAction = null;
      el('band').hidden = true;
      message();
    };
    el('personal').onchange = () => {
      pendingAction = null;
      el('profile').hidden = !el('personal').checked;
      message();
    };
    el('writer').oninput = () => { pendingAction = null; message(); };
    el('clear').onclick = () => {
      const name = writer();
      if (name === '') return;
      confirmAction('clear','Press Clear learning again to delete this writer’s examples and review history.',async () => {
        const request = ++serial;
        setWriterBusy(true);
        try {
          await NativeBridge.forgetHandwriting(name);
          if (request === serial) message('Local examples and review history cleared.');
        } catch {
          if (request === serial) message('Could not clear data. Please try again.');
        } finally {
          if (request === serial) setWriterBusy(false);
        }
      });
    };
  }
  window.SheetScanner = { bind, back, reset };
})();
