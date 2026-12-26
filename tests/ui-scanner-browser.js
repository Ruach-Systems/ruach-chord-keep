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
    const sampleStats = {
      reviews:[11,13,12,14,15,16].map((matches,i) => ({
        at:Date.UTC(2026,11,15+i), groups:16, matches, originalMatches:Math.min(12,matches),
        uses:i, compared:i, kept:Math.max(0,i-1)
      })),
      examples:[
        { reading:'B6',correction:'Bb',uses:9,compared:9,kept:8,learnedAt:Date.UTC(2026,11,16),lastUsedAt:Date.UTC(2026,11,20) },
        { reading:'D/F',correction:'D/F#',uses:6,compared:6,kept:2,learnedAt:Date.UTC(2026,11,17),lastUsedAt:Date.UTC(2026,11,18) },
        { reading:'<i>',correction:'[C]',uses:0,compared:0,kept:0,learnedAt:null,lastUsedAt:null }
      ]
    };
    let stats = () => sampleStats;
    const snapshot = {'chord-library-tour-seen':'2.4','chord-library-tour-features-seen':'2.4'};
    await NativeBridge.initialize({ invokeMethodAsync: async (method,...args) => {
      calls.push([method,...args]);
      if (method === 'ScanHandwriting') return scan();
      if (method === 'AcceptHandwriting') return args[2] ? 1 : 0;
      if (method === 'GetHandwritingDashboard') return stats();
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
    if (new URLSearchParams(location.search).get('theme') === 'light')
      document.documentElement.dataset.theme = 'light';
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
    click('dashboard-open');
    check(!invoked('GetHandwritingDashboard').length,'Dashboard requires a named local writer');
    update($('scan-writer'),'Alex');
    if (view === 'empty') stats = () => ({reviews:[],examples:[]});
    click('dashboard-open');
    await frame();
    const dashboard = $('scan-dashboard');
    if (view === 'dashboard' || view === 'empty') return;
    check(invoked('GetHandwritingDashboard')[0][1] === 'Alex' && fits() &&
      dashboard.querySelector('.learning-scope').textContent.includes('Alex'),'Dashboard uses the selected writer and fits');
    check(dashboard.querySelector('.learning-score strong').textContent === '93.8%' &&
      dashboard.querySelector('.learning-change').textContent === '+18.8 pts' &&
      dashboard.querySelectorAll('.learning-graph polyline').length === 2,'Comparable windows and both chart series');
    check([...dashboard.querySelectorAll('.learning-axis span')].every(t => t.offsetHeight <= 17),
      'Chart percentages stay horizontal on phones');
    check(dashboard.querySelectorAll('.learning-point').length === 6 &&
      dashboard.querySelector('.learning-counts').textContent.includes('10/15'),'Scan trend and kept suggestions');
    check(dashboard.querySelector('.learning-pairs bdi').textContent === 'B6' &&
      dashboard.querySelector('.learning-pairs').textContent.includes('<i>') &&
      !dashboard.querySelector('.learning-pairs i'),'Most-used pair first and saved text rendered literally');
    const sort = dashboard.querySelector('.learning-sort');
    sort.value = 'learnedAt';
    sort.dispatchEvent(new Event('change'));
    check(dashboard.querySelector('.learning-pairs bdi').textContent === 'D/F','Can sort by newest correction');
    dashboard.querySelector('.learning-log summary').click();
    check(dashboard.querySelectorAll('.learning-log .learning-row').length === 6 && fits(),'Review history fits');
    SheetScanner.back();
    check(dialog.open && dashboard.hidden && !dashboard.textContent && $('scan-writer').value === 'Alex',
      'Back clears the dashboard and returns to scanner');
    stats = () => ({reviews:[],examples:[]});
    click('dashboard-open');
    await frame();
    check(dashboard.textContent.includes('No score yet') && dashboard.textContent.includes('No saved corrections') &&
      !dashboard.querySelector('.learning-score'),'Empty writer has no invented score');
    click('dashboard-back');
    stats = () => ({reviews:[sampleStats.reviews[0]],examples:[]});
    click('dashboard-open');
    await frame();
    check(!dashboard.querySelector('.learning-change') && !dashboard.querySelector('.learning-graph') &&
      dashboard.textContent.includes('another comparable scan'),'Single scan has no fabricated trend');
    click('dashboard-back');
    stats = () => Promise.reject(new Error('unavailable'));
    click('dashboard-open');
    await frame();
    check(dashboard.hidden && !dashboard.textContent && $('scan-status').textContent.includes('Could not open'),
      'Read failure leaves scanning available');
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
    check(invoked('AcceptHandwriting').at(-1)[2] === corrected && invoked('AcceptHandwriting').at(-1)[3] === true,'Saving examples requires separate consent');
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
    stats = () => sampleStats;
    click('dashboard-open');
    await frame();
    check(invoked('GetHandwritingDashboard').at(-1)[1] === null &&
      dashboard.querySelector('.learning-scope').textContent.includes('Current account'),'Account dashboard trusts native scope');
    click('dashboard-back');
    scan = () => sheet;
    click('image');
    await frame();
    const fresh = '  [C]   (G) | - .\n\n    D/F#   Bb  ';
    update(edit,fresh);
    check($('scan-accept').textContent === 'Use text' && !destination.value,'Blank draft still empty during review');
    click('accept');
    await frame();
    check(destination.value === fresh && invoked('AcceptHandwriting').at(-1)[2] === fresh && invoked('AcceptHandwriting').at(-1)[3] === false,
      'Use text keeps leading and trailing spaces and blank lines without learning');
    $('song-title-input').value = 'Scanner fixture';
    $('song-form').dispatchEvent(new Event('submit',{bubbles:true,cancelable:true}));
    await NativeBridge.flush();
    const saved = invoked('SaveStorage').at(-1)[1];
    const songs = JSON.parse(saved['chord-library-songs']);
    check(songs.length === 1 && songs[0].content === fresh && !JSON.stringify(saved).includes(image.slice(0,64)) &&
      !JSON.stringify(saved).includes('Alex') && !JSON.stringify(saved).includes('lastUsedAt'),
      'Only the approved text reaches song storage');
    $('btn-add-song').click();
    open();
    click('personal');
    let resolveDashboard;
    stats = () => new Promise(resolve => { resolveDashboard = resolve; });
    click('dashboard-open');
    await frame();
    NativeBridge.replaceSnapshot({...snapshot},true);
    resolveDashboard(sampleStats);
    await frame();
    check(!dialog.open && dashboard.hidden && !dashboard.textContent,'Late dashboard data discarded after account switch');
  } catch (error) {
    results.push('FAIL ' + error.stack);
  }
  const report = document.createElement('pre');
  report.style.cssText = 'background:white;color:black;margin:0;white-space:pre-wrap;overflow:auto;height:100%';
  report.textContent = results.join('\n');
  document.body.replaceChildren(report);
})();
