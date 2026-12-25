(function () {
  'use strict';

  // Musical notes for transposition
  const NOTES = ['C', 'C#', 'D', 'D#', 'E', 'F', 'F#', 'G', 'G#', 'A', 'A#', 'B'];
  const NOTES_FLAT = ['C', 'Db', 'D', 'Eb', 'E', 'F', 'Gb', 'G', 'Ab', 'A', 'Bb', 'B'];

  // Regex for matching chord patterns
  // Recognize chord suffixes, not arbitrary words beginning with a note plus "m".
  // The old [a-z0-9]* suffix transposed lyrics such as "Amazing" into "C#mazing".
  const QUALITY = '(?:(?:maj|Maj|min|dim|aug|sus[24]?|add|m|M)\\d*|\\d+)(?:(?:maj|Maj|min|dim|aug|sus[24]?|add)\\d*|[#b]\\d+)*';
  const CHORD_RE = () => new RegExp(
    `(?<![A-Za-z])([A-G][#b]?)(${QUALITY})?(\\/[A-G][#b]?(?:${QUALITY})?)?(?![a-zA-Z0-9#b])`,
    'g'
  );
  const CHORD_TOKEN_RE = () => new RegExp(
    `^[A-G][#b]?(?:${QUALITY})?(?:\\/[A-G][#b]?(?:${QUALITY})?)?$`
  );
  const SONG_QR_TYPE = 'cl-song';
  const SONG_QR_VERSION = 1;

  // ================================================
  // Transposition Functions
  // ================================================

  /**
   * Transpose a single note by the given number of steps
   */
  function transposeNote(note, steps) {
    let index = NOTES.indexOf(note);
    const useFlat = index === -1;
    if (useFlat) index = NOTES_FLAT.indexOf(note);
    if (index === -1) return note;
    const newIndex = ((index + steps) % 12 + 12) % 12;
    return useFlat ? NOTES_FLAT[newIndex] : NOTES[newIndex];
  }

  /**
   * Transpose all chords in a text string
   */
  function transposeText(text, steps) {
    if (!text || steps === 0) return text || '';
    return text.replace(CHORD_RE(), (_, root, quality, slash) => {
      const newRoot = transposeNote(root, steps);
      let result = newRoot + (quality || '');
      if (slash) {
        const match = slash.match(/^\/([A-G][#b]?)(.*)/);
        if (match) {
          result += '/' + transposeNote(match[1], steps) + (match[2] || '');
        } else {
          result += slash;
        }
      }
      return result;
    });
  }

  /**
   * Convert a note to the preferred notation (sharp/flat/original)
   */
  function convertNoteNotation(note, notationPref) {
    if (notationPref === 'original') return note;
    let index = NOTES.indexOf(note);
    if (index === -1) index = NOTES_FLAT.indexOf(note);
    if (index === -1) return note;
    return notationPref === 'sharp' ? NOTES[index] : NOTES_FLAT[index];
  }

  /**
   * Apply notation preference to all chords in text
   */
  function applyNotationPreference(text, notationPref = 'original') {
    if (!text || notationPref === 'original') return text || '';
    return text.replace(CHORD_RE(), (match, root, quality, slash) => {
      let result = convertNoteNotation(root, notationPref) + (quality || '');
      if (slash) {
        const m = slash.match(/^\/([A-G][#b]?)(.*)/);
        if (m) {
          result += '/' + convertNoteNotation(m[1], notationPref) + (m[2] || '');
        } else {
          result += slash;
        }
      }
      return result;
    });
  }

  /**
   * Highlight chords in text with HTML spans
   */
  function highlightChords(text, notationPref = 'original') {
    if (!text) return '';
    const converted = applyNotationPreference(text, notationPref);
    const escaped = converted
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;');
    // Protect bracketed directions before chord matching. A strict full-token
    // check prevents labels such as [Chorus] and [Bridge] from being mistaken
    // for short chords simply because they begin with C or B.
    const bracketCommands = [];
    const protectedText = escaped.replace(/\[([^\]]+)\]/g, (match, inner) => {
      if (CHORD_TOKEN_RE().test(inner)) return match;
      const index = bracketCommands.push('<span class="bracket-command">' + match + '</span>') - 1;
      return '\uE000' + index + '\uE001';
    });

    // Highlight chords outside protected bracket commands.
    let result = protectedText.replace(CHORD_RE(), (match) => {
      return '<span class="chord">' + match + '</span>';
    });

    result = result.replace(/\uE000(\d+)\uE001/g, (_, index) => bracketCommands[Number(index)]);
    return result;
  }

  function normalizeSongPayload(raw) {
    if (!raw || typeof raw !== 'object') return null;
    const title = String(raw.title || raw.n || '').trim();
    const artist = String(raw.artist || raw.a || '').trim();
    const content = String(raw.content || raw.c || '');
    if (!title || !content) return null;
    return { title, artist, content };
  }

  function extractSongFromParsedData(data) {
    if (!data || typeof data !== 'object') return null;
    if (data.type === 'single-song' && data.song) {
      return normalizeSongPayload(data.song);
    }
    if (data.t === SONG_QR_TYPE && Number(data.v) === SONG_QR_VERSION) {
      return normalizeSongPayload(data);
    }
    if (Array.isArray(data.songs) && data.songs.length > 0) {
      return normalizeSongPayload(data.songs[0]);
    }
    return normalizeSongPayload(data);
  }

  function compressForQr(content) {
    if (!content) return '';
    const sectionRe = /^\s*\[.+\]\s*$/;
    const headerRe = /^(INTRO|VERSE|CHORUS|BRIDGE|OUTRO|INSTRUMENTAL|PRE-CHORUS|INTERLUDE|TAG|ENDING|KEY:)/i;
    const lines = content.split('\n');
    const kept = [];
    for (const line of lines) {
      const trimmed = line.trim();
      if (!trimmed) { kept.push(''); continue; }
      if (sectionRe.test(trimmed) || headerRe.test(trimmed)) { kept.push(trimmed); continue; }
      const chordRe = CHORD_RE();
      if (chordRe.test(trimmed)) {
        kept.push(stripLyricsFromLine(trimmed));
        continue;
      }
      if (/^[-|/\\=_~]+$/.test(trimmed)) { kept.push(trimmed); continue; }
    }
    return kept.join('\n').replace(/\n{3,}/g, '\n\n').trim();
  }

  function stripLyricsFromLine(line) {
    const re = CHORD_RE();
    let lastChordEnd = 0;
    let m;
    while ((m = re.exec(line)) !== null) { lastChordEnd = m.index + m[0].length; }
    if (lastChordEnd === 0) return line;
    const after = line.substring(lastChordEnd);
    // Keep trailing separators and any bracketed commands like [to instrumental]
    const keepMatch = after.match(/^[\s|/\\()\-_~]*(\[.+\])?\s*/);
    return line.substring(0, lastChordEnd) + (keepMatch ? keepMatch[0].trimEnd() : '');
  }

  window.ChordSheet = Object.freeze({
    transposeText, applyNotationPreference, highlightChords, extractSongFromParsedData,
    compressForQr, SONG_QR_TYPE, SONG_QR_VERSION
  });
})();
