(async () => {
  'use strict';
  const $ = id => document.getElementById(id);
  const results = [], calls = [];
  const frame = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  const check = (condition, name) => {
    if (!condition) throw new Error(name);
    results.push('PASS ' + name);
  };
  const invoked = method => calls.filter(c => c[0] === method);
  const click = id => $('scan-' + id).click();
  const update = (input, text) => {
    input.value = text;
    input.dispatchEvent(new Event('input', { bubbles:true }));
  };
  try {
    $('app').innerHTML = await (await fetch('../src/ChordLibrary.Shared/Assets/library.html', {cache:'no-store'})).text();
    document.querySelector('.app-product-logo').src = '../src/ChordLibrary.Shared/wwwroot/images/chordkeep.svg';
    const sample = new Image();
    sample.src = 'ChordLibrary.Native.Tests/Handwriting/tst_UJI_W15.png';
    await sample.decode();
    const canvas = document.createElement('canvas');
    canvas.width = sample.width;
    canvas.height = sample.height;
    canvas.getContext('2d').drawImage(sample,0,0);
    const image = canvas.toDataURL('image/jpeg').split(',')[1];
    const sheet = {image,lines:[
      {text:'A   B   C   D   E   F   G', top:900, height:1700},
      {text:'B6   F#   D/F#   Am', top:4050, height:1700, review:true},
      {text:'[C]   (G)   |   -   .', top:7200, height:1700, review:true}
    ]};
    let scan = () => sheet;
    const snapshot = {'chord-library-tour-seen':'2.4','chord-library-tour-features-seen':'2.4'};
    await NativeBridge.initialize({ invokeMethodAsync: async (method,...args) => {
      calls.push([method,...args]);
      if (method === 'ScanHandwriting') return scan();
      if (method === 'AcceptHandwriting') return args[1] ? 1 : 0;
    }}, snapshot);
    NativeBridge.configure({native:false});
    check($('btn-scan-sheet').classList.contains('hidden'),'Hidden in preview');
    NativeBridge.configure({native:true,qrImport:true,handwriting:true});
    await libraryLoader.load();
    await frame();
    $('btn-add-song').click();
    await frame();
    const dialog = $('sheet-scan'), edit = $('scan-editor'), destination = $('song-content-input');
    const open = () => $('btn-scan-sheet').click();
    const view = new URLSearchParams(location.search).get('view');
    const fits = () => dialog.scrollWidth <= dialog.clientWidth + 1 && dialog.offsetWidth <= innerWidth;
    check($('btn-scan-sheet').offsetWidth > 0,'Scan action available from Add song');
    if (view === 'add') return;
    open();
    check(dialog.open && fits() && !$('scan-personal').checked,'Start layout and default privacy');
    if (view === 'start') return;
    update(destination,'Intro');
    click('image');
    await frame();
    await $('scan-preview').decode();
    check(fits() && destination.value === 'Intro' && $('scan-learn-label').hidden,'Review layout and private draft');
    if (view === 'review') return;
    $('scan-flags').firstChild.click();
    check(edit.value.slice(edit.selectionStart,edit.selectionEnd) === sheet.lines[1].text &&
      !$('scan-band').hidden,'Check selects uncertain line and marks the source image');
    click('zoom');
    check($('scan-picture').scrollWidth > $('scan-picture').clientWidth,'Preview zoom');
    const corrected = edit.value.replace('B6','Bb');
    update(edit,corrected);
    click('accept');
    await frame();
    check(!dialog.open && destination.value === 'Intro\n'+corrected && !invoked('AcceptHandwriting')[0][2],
      'Append preserves draft, separators and spaces without learning');
    check(!LibraryStorage.getItem('chord-library-songs') || LibraryStorage.getItem('chord-library-songs') === '[]',
      'Review does not save a song');
    open();
    click('personal');
    click('camera');
    check(invoked('ScanHandwriting').length === 1,'Guest cannot share unnamed examples');
    update($('scan-writer'),'Alex');
    click('clear');
    check(!invoked('ForgetHandwriting').length,'Deletion requires confirmation');
    click('clear');
    await frame();
    check(invoked('ForgetHandwriting')[0][1] === 'Alex','Clears selected writer');
    click('camera');
    await frame();
    const request = invoked('ScanHandwriting').at(-1);
    check(request[2] && request[3] && request[4] === 'Alex' && !$('scan-learn').checked,'Camera, guest and separate learning consent');
    if (view === 'personal') return;
    update(edit,corrected);
    click('learn');
    click('accept');
    await frame();
    check(invoked('AcceptHandwriting').at(-1)[2] === corrected,'Only opted-in corrections cross the bridge');
    open();
    check(!$('scan-personal').checked && !$('scan-writer').value,'Fresh consent on next scan');
    click('image');
    await frame();
    update(edit,'changed');
    SheetScanner.back();
    check(dialog.open && !$('scan-status').hidden,'Accidental Back protects corrections');
    SheetScanner.back();
    check(!dialog.open && !edit.value && !$('scan-preview').hasAttribute('src'),'Confirmed close drops review data');
    let done;
    scan = () => new Promise(resolve => { done = resolve; });
    open();
    click('image');
    await frame();
    NativeBridge.replaceSnapshot({...snapshot},true);
    done(sheet);
    await frame();
    check(!dialog.open && !destination.value && !edit.value && !$('scan-preview').hasAttribute('src'),
      'Late results after library switch ignored');
    check(invoked('CancelHandwriting').at(-1)[1] === invoked('ScanHandwriting').at(-1)[1],
      'Cancels the active native request');
    NativeBridge.setAccount({signedIn:true});
    $('btn-add-song').click();
    open();
    click('personal');
    check($('scan-writer-label').hidden,'Account scope comes from the native host');
    scan = () => sheet;
    click('image');
    await frame();
    const fresh = '  [C]   (G) | - .\n\n    D/F#   Bb  ';
    update(edit,fresh);
    check($('scan-accept').textContent === 'Use text' && !destination.value,'Blank draft still empty during review');
    click('accept');
    await frame();
    check(destination.value === fresh && invoked('AcceptHandwriting').at(-1)[2] === null,
      'Use text keeps leading and trailing spaces and blank lines without learning');
    $('song-title-input').value = 'Scanner fixture';
    $('song-form').dispatchEvent(new Event('submit',{bubbles:true,cancelable:true}));
    await NativeBridge.flush();
    const saved = invoked('SaveStorage').at(-1)[1];
    const songs = JSON.parse(saved['chord-library-songs']);
    check(songs.length === 1 && songs[0].content === fresh && !JSON.stringify(saved).includes(image.slice(0,64)) &&
      !JSON.stringify(saved).includes('Alex'),'Only the approved text reaches song storage');
  } catch (error) {
    results.push('FAIL ' + error.stack);
  }
  const report = document.createElement('pre');
  report.style.cssText = 'background:white;color:black;margin:0;white-space:pre-wrap;overflow:auto;height:100%';
  report.textContent = results.join('\n');
  document.body.replaceChildren(report);
})();
