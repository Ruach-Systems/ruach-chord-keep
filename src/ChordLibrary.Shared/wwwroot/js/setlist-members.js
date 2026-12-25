// Keep visible positions separate from stored positions. A missing song can
// later arrive via sync, and repeated songs are independent setlist entries.
(function () {
  'use strict';
  function resolve(library, songIds) {
    const byId = new Map(library.map(song => [song.id, song]));
    const songs = [], ids = [], indices = [];
    songIds.forEach((id, index) => {
      const song = byId.get(id);
      if (!song) return;
      songs.push(song);
      ids.push(id);
      indices.push(index);
    });
    return { songs, ids, indices };
  }

  function position(ids, id, preferred) {
    return ids[preferred] === id ? preferred : ids.indexOf(id);
  }

  // Positions are captured in ascending order at deletion. Keep later additions,
  // and append any restored positions that now fall beyond a shortened list.
  function restore(songIds, id, positions) {
    const restored = [];
    let current = 0;
    for (const index of positions) {
      while (current < songIds.length && restored.length < index) restored.push(songIds[current++]);
      restored.push(id);
    }
    return restored.concat(songIds.slice(current));
  }

  // Undo can insert entries before another song which is now open, including
  // duplicate occurrences of that song. Count only the previously visible rows.
  function positionAfterRestore(ids, restoredId, index) {
    let previous = -1;
    for (let i = 0; i < ids.length; i++) {
      if (ids[i] === restoredId) continue;
      if (++previous === index) return i;
    }
    return -1;
  }

  window.SetlistMembers = Object.freeze({ resolve, position, restore, positionAfterRestore });
})();
