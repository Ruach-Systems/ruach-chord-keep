(function () {
  'use strict';

  const sum = (rows,key) => rows.reduce((total,row) => total + row[key],0);
  const percent = value => Number(value.toFixed(1)) + '%';
  const plural = (number,word) => number + ' ' + word + (number === 1 ? '' : 's');
  const date = time => new Date(time).toLocaleDateString(undefined,{month:'short',day:'numeric',year:'numeric'});

  // Compare equal, non-overlapping windows and weight each group equally.
  function summarize(reviews) {
    const points = reviews.filter(row => row.groups > 0);
    const size = Math.min(5,Math.floor(points.length / 2)) || points.length;
    const recent = points.slice(-size);
    const prior = points.slice(-2*size,-size);
    const groups = sum(recent,'groups');
    const rate = rows => 100 * sum(rows,'matches') / sum(rows,'groups');
    return {
      points,size,groups,matches:sum(recent,'matches'),
      current:groups ? rate(recent) : null,
      base:groups ? 100 * sum(recent,'originalMatches') / groups : null,
      previous:prior.length ? rate(prior) : null,
      uses:sum(reviews,'uses'), compared:sum(reviews,'compared'), kept:sum(reviews,'kept')
    };
  }

  // Different handwriting samples can represent the same correction.
  function pairs(examples) {
    const result = new Map();
    for (const sample of examples) {
      const key = JSON.stringify([sample.reading,sample.correction]);
      if (!result.has(key)) result.set(key,{...sample, samples:1});
      else {
        const pair = result.get(key);
        pair.samples++;
        pair.uses += sample.uses;
        pair.compared += sample.compared;
        pair.kept += sample.kept;
        pair.learnedAt = Math.max(pair.learnedAt || 0,sample.learnedAt || 0);
        pair.lastUsedAt = Math.max(pair.lastUsedAt || 0,sample.lastUsedAt || 0);
      }
    }
    return Array.from(result.values());
  }

  function add(parent,tag,style,text) {
    const node = document.createElement(tag);
    if (style) node.className = style;
    if (text !== undefined) node.textContent = text;
    parent.append(node);
    return node;
  }

  function plot(host,points) {
    const graph = add(host,'div','learning-graph');
    const axis = add(graph,'div','learning-axis');
    for (const label of ['100%','50%','0%']) add(axis,'span','',label);
    function svg(parent,name,attributes) {
      const node = document.createElementNS('http://www.w3.org/2000/svg',name);
      for (const [key,value] of Object.entries(attributes)) node.setAttribute(key,value);
      parent.append(node);
      return node;
    }
    const chart = svg(graph,'svg',{viewBox:'0 0 300 100',preserveAspectRatio:'none','aria-hidden':'true'});
    for (const y of [0,50,100]) svg(chart,'line',{x1:0,x2:300,y1:y,y2:y,class:'learning-gridline'});
    for (const key of ['originalMatches','matches']) {
      const values = points.map((row,i) => [300*i/(points.length-1),100-100*row[key]/row.groups]);
      svg(chart,'polyline',{points:values.map(pair => pair.join(',')).join(' '),
        class:key === 'matches' ? 'learning-personal-line' : 'learning-base-line'});
      if (key === 'matches') for (const [x,y] of values) {
        const marker = add(graph,'i','learning-point');
        marker.style.left = x/3 + '%';
        marker.style.top = y + '%';
      }
    }
    const labels = add(host,'div','learning-dates scan-caption');
    const first = new Date(points[0].at), last = new Date(points.at(-1).at);
    const format = first.toDateString() === last.toDateString() ?
      {hour:'numeric',minute:'2-digit'} : {month:'short',day:'numeric'};
    const tick = new Intl.DateTimeFormat(undefined,format);
    const distinct = tick.format(first) !== tick.format(last);
    add(labels,'span','',distinct ? tick.format(first) : 'Oldest');
    add(labels,'span','',plural(points.length,'scored scan'));
    add(labels,'span','',distinct ? tick.format(last) : 'Latest');
  }

  function accuracy(host,stats) {
    const card = add(host,'div','learning-card');
    add(card,'h4','','Estimated accuracy');
    if (!stats.size) {
      add(card,'p','scan-caption','No score yet. Check a scan with personal examples on, then use the text. Keep the same number of lines and groups to compare readings.');
      return;
    }
    const score = add(card,'div','learning-score');
    add(score,'strong','',percent(stats.current));
    if (stats.previous !== null) {
      const change = Number((stats.current-stats.previous).toFixed(1));
      const delta = change === 0 ? 'No change' :
        (change > 0 ? '+' : '−') + Math.abs(change) + (Math.abs(change) === 1 ? ' pt' : ' pts');
      add(score,'span','learning-change',delta);
      add(score,'span','scan-caption','from ' + percent(stats.previous));
    }
    const period = stats.size === 1 ? 'Latest scored scan' : 'Latest ' + stats.size + ' scored scans';
    add(card,'p','scan-caption',period + ' · ' + stats.matches + '/' + stats.groups + ' matched');
    const legend = add(card,'div','learning-legend');
    add(legend,'span','learning-with','Personal ' + percent(stats.current));
    add(legend,'span','learning-without','Original ' + percent(stats.base));
    if (stats.points.length > 1) plot(card,stats.points);
    else add(card,'p','scan-caption','Use another comparable scan to see a trend.');
    const help = add(card,'details','learning-help');
    add(help,'summary','','How accuracy is estimated');
    add(help,'p','scan-caption','We compare groups of text with what you accepted. Unchanged readings count as matches, even if you missed a mistake. Spacing is ignored. If the group count changes, we skip that line. If the line count changes, we skip the page.');
    add(help,'p','scan-caption','Original shows the same scans without personal corrections. The change compares the latest scored scans with the preceding equal number, up to five in each period. Every group has the same weight.');
  }

  function history(host,reviews,stats) {
    const list = add(host,'details','learning-log');
    add(list,'summary','','Review history · ' + plural(reviews.length,'scan'));
    add(list,'p','scan-caption','Newest first. Applied counts each suggestion when you use or append a scan. Kept counts the ones you left unchanged.');
    if (stats.uses !== stats.compared)
      add(list,'p','scan-caption',plural(stats.uses-stats.compared,'suggestion') + ' excluded from the kept rate because the layout changed.');
    for (const row of [...reviews].reverse()) {
      const entry = add(list,'div','learning-row');
      const when = add(entry,'div');
      add(when,'strong','',date(row.at));
      add(when,'div','scan-caption',new Date(row.at).toLocaleTimeString(undefined,{hour:'numeric',minute:'2-digit'}));
      const detail = add(entry,'div');
      add(detail,'strong','',row.groups ? row.matches + '/' + row.groups + ' matched' : 'Unscored');
      if (row.groups) add(detail,'div','scan-caption','Original ' + percent(100*row.originalMatches/row.groups) +
        ' → ' + percent(100*row.matches/row.groups));
      add(detail,'div','scan-caption',row.uses + ' applied · ' + row.kept + ' kept');
    }
  }

  function examples(host,samples) {
    const rows = pairs(samples);
    const title = add(host,'div','learning-heading');
    add(title,'h4','','Learned corrections');
    if (!rows.length) {
      add(host,'p','scan-caption','No saved corrections yet. Edit a reading, check “Remember my corrections on this device” and use the text.');
      return;
    }
    const sort = add(title,'select','learning-sort');
    sort.setAttribute('aria-label','Sort learned corrections');
    add(sort,'option','','Most used').value = 'uses';
    add(sort,'option','','Newest').value = 'learnedAt';
    add(sort,'option','','Last used').value = 'lastUsedAt';
    const list = add(host,'div','learning-pairs');
    const renderRows = () => {
      list.replaceChildren();
      const sorted = [...rows].sort((a,b) => b[sort.value]-a[sort.value] || b.learnedAt-a.learnedAt);
      for (const row of sorted) {
        const entry = add(list,'div','learning-row');
        const labels = add(entry,'div');
        const pair = add(labels,'div','learning-pair');
        add(pair,'bdi','',row.reading);
        add(pair,'span','','→');
        add(pair,'bdi','',row.correction);
        const age = row.lastUsedAt ? 'Last used ' + date(row.lastUsedAt) :
          row.learnedAt ? 'Learned ' + date(row.learnedAt) : 'Earlier version';
        add(labels,'div','scan-caption',plural(row.samples,'example') + ' · ' + age);
        const counts = add(entry,'div');
        add(counts,'strong','',plural(row.uses,'use'));
        add(counts,'div','scan-caption',row.compared ? row.kept + '/' + row.compared + ' kept' :
          row.uses ? 'Unscored' : 'No recorded uses');
      }
    };
    sort.onchange = renderRows;
    renderRows();
    add(host,'p','scan-caption',plural(samples.length,'saved example') + ' of 256. Uses cover each example’s recorded history. Earlier examples start with zero uses.');
  }

  function render(host,data,writer) {
    host.replaceChildren();
    const {examples:samples,reviews} = data;
    const stats = summarize(reviews);
    const scope = add(host,'div','learning-scope');
    add(scope,'strong','',writer || 'Current account');
    add(scope,'span','scan-caption','This device');
    accuracy(host,stats);
    if (reviews.length) {
      const counters = add(host,'div','learning-counts');
      const values = [[reviews.length,'Scans'],[stats.uses,'Applied'],
        [stats.compared ? stats.kept + '/' + stats.compared : '—','Kept']];
      for (const [value,label] of values) {
        const cell = add(counters,'div');
        add(cell,'strong','',value);
        add(cell,'div','scan-caption',label);
      }
      add(host,'p','scan-caption','Up to 30 recent scans. Kept shows how many comparable suggestions you accepted.');
      history(host,reviews,stats);
    }
    examples(host,samples);
  }

  window.LearningDashboard = {render,summarize,pairs};
})();
