// Both hosts and browser regression fixtures load the same dependency graph.
(function () {
  'use strict';
  const source = new URL(document.currentScript.src);
  const files = ['qrcode.js', 'setlist-sort.js', 'setlist-members.js', 'chord-sheet.js', 'chord-palette.js',
    'view-updates.js', 'learning-dashboard.js', 'sheet-scanner.js', 'reader-output.js', 'performance.js', 'app.js'];

  window.libraryLoader = {
    async load() {
      for (const file of files) {
        await new Promise((resolve, reject) => {
          const script = document.createElement('script');
          script.src = new URL(file + source.search, source).href;
          script.onload = resolve;
          script.onerror = () => reject(new Error('Could not load ' + file));
          document.body.appendChild(script);
        });
      }
    }
  };
})();
