const { test } = require('node:test');
const assert = require('node:assert/strict');
const { PerformanceSession, advanceScroll, directionForKey } = require('../src/ChordLibrary.Shared/wwwroot/js/performance.js');
const songs = [{ id:'a', title:'A', content:'C|', twoColumn:false }, { id:'b', title:'B', content:'G|' }];
test('snapshot preserves duplicate occurrences and skips unresolved entries', () => {
  const session = new PerformanceSession(songs, ['a', 'missing', 'b', 'a'], 2);
  assert.equal(session.missing, 1);
  assert.deepEqual(session.entries.map(e => e.song.id), ['a','b','a']);
  assert.equal(session.index, 2);
  session.current.song.content = 'Changed';
  assert.equal(songs[0].content, 'C|');
  assert.equal(session.entries[0].song.content, 'C|');
});
test('navigation is bounded and preserves independent positions for repeated songs', () => {
  const session = new PerformanceSession(songs, ['a','b','a']);
  assert.equal(session.move(-1, 100), false);
  assert.equal(session.move(1, 120), true);
  assert.equal(session.move(1, 240), true);
  assert.equal(session.move(1, 360), false);
  assert.equal(session.move(-1, 360), true);
  assert.equal(session.current.scroll, 240);
  session.move(-1, 250);
  assert.equal(session.current.scroll, 120);
  session.patch({transposeSteps:3});
  assert.equal(session.entries[2].song.transposeSteps, 3);
  assert.equal(songs[0].transposeSteps, undefined);
});
test('empty session and extreme starting positions are safe', () => {
  assert.equal(new PerformanceSession([], ['missing']).current, undefined);
  assert.equal(new PerformanceSession(songs,['a','b'],99).index, 1);
});
test('elapsed-time scrolling is frame independent and bounded at bottom', () => {
  for (let speed=0; speed<5; speed++) {
    let a=0,b=0;
    for(let i=0;i<10;i++) a=advanceScroll(a,100,speed,1000);
    for(let i=0;i<100;i++) b=advanceScroll(b,10,speed,1000);
    assert.ok(Math.abs(a-b)<0.001);
  }
  assert.equal(advanceScroll(99,100,4,100),100);
  assert.equal(advanceScroll(10,-100,2,100),10);
  assert.equal(advanceScroll(10,60000,2,100),12.4);
});

test('only the selected pedal pair turns pages, with left and right always available', () => {
  for (const mode of ['off','page','vertical','constructor']) {
    assert.equal(directionForKey('ArrowLeft', mode),-1);
    assert.equal(directionForKey('ArrowRight', mode),1);
    assert.equal(directionForKey('PageDown', mode),mode==='page' ? 1 : 0);
    assert.equal(directionForKey('PageUp', mode),mode==='page' ? -1 : 0);
    assert.equal(directionForKey('ArrowDown', mode),mode==='vertical' ? 1 : 0);
    assert.equal(directionForKey('ArrowUp', mode),mode==='vertical' ? -1 : 0);
    assert.equal(directionForKey('Tab', mode),0);
  }
});

test('a repeated sheet snapshot only copies reader fields', () => {
  const original = { ...songs[0], privateExtra: { value:'unused' }, content:'x'.repeat(100000) };
  const session = new PerformanceSession([original],Array(10000).fill('a'));
  assert.equal(session.entries[9999].song.content,original.content);
  assert.equal('privateExtra' in session.current.song,false);
  assert.notEqual(session.current.song,session.entries[1].song);
});
