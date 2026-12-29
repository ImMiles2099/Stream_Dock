// Read media and controls in this frame, including separate ad and preview elements.
() => {
  const clean = s => (s || '').replace(/\s+/g,' ').trim().slice(0,100);
  const roots = [document];
  for (const root of roots) {
    for (const el of root.querySelectorAll('video-player,media-player,[data-player],.player')) {
      if (el.shadowRoot && roots.length<10) roots.push(el.shadowRoot);
    }
  }
  const videos = roots.flatMap(root=>Array.from(root.querySelectorAll('video')))
    .filter(v => !/(^|\/)_?blank\.mp4([?#]|$)/i.test(v.currentSrc || v.src));
  if (!videos.length) return [];
  const recent = performance.getEntriesByType('resource').filter(e=>
    (/\.(?:m3u8|mpd)(?:$|[?#])/i.test(e.name) || /dash\+xml|mpegurl/i.test(e.contentType||'')) &&
    ['xmlhttprequest','fetch','video','other'].includes(e.initiatorType))
    .sort((a,b)=>b.startTime-a.startTime).slice(0,12);
  const stamp=recent.length ? Math.round(performance.timeOrigin+recent[0].startTime) : 0;
  const rank = v => (!v.paused && !v.ended ? 1e9 : 0) + v.clientWidth*v.clientHeight;
  const results=[];
  let usedPlaylist=false;
  for (const video of videos.sort((a,b)=>rank(b)-rank(a)).slice(0,40)) {
    const direct = /^https?:/.test(video.currentSrc) ? video.currentSrc : '';
    const ad = !!video.closest('.rmp-ad-container,.rmp-ad-vast-video-player,.ima-ad-container,.vjs-ad-playing,[data-ad-slot],[data-vast],.ad-player,.ad-container') ||
      /(?:^|[\s._-])(?:preroll|midroll|postroll|vast|ad|ads|advertising)(?:$|[\s._-])/i.test(video.className+' '+video.id);
    // A standalone ad must not steal the programme's most recent manifest.
    if (!direct && (usedPlaylist || ad)) continue;
    if (!direct) usedPlaylist=true;
    const container=video.closest('.allplay,.video-js,.player,[data-player],.player-container');
    const player=container || (videos.length>1 ? video : video.getRootNode());
    const label = (name, extra='') => {
      const selector=[
        '.'+name+'Select .ultimateSelect_valueTrigger-label',
        '.'+name+'Select .ultimateSelect_option__isSelected',
        '.'+name+'Select [aria-selected=true]',
        '.'+name+'Select .selected',
        '[data-player-'+name+'][aria-selected=true]',
        'select[name*="'+name+'" i]', 'select[id*="'+name+'" i]', 'select[class*="'+name+'" i]',
        extra
      ].filter(Boolean);
      for(const root of player===document || videos.length>1 ? [player] : [player,document]) {
        for (const q of selector) {
          const node=root.querySelector(q);
          if (!node) continue;
          const text=clean(node.tagName==='SELECT' ? node.selectedOptions[0]?.textContent : node.textContent);
          if (text) return text;
        }
      }
      return '';
    };
    const choices=Array.from(player.querySelectorAll('.selects .select > button.select__item'),
      el=>clean(el.textContent)).filter(Boolean);
    const season=choices.find(t=>/^сезон\s*\d+$/i.test(t));
    const episode=choices.find(t=>/^серия\s*\d+$/i.test(t));
    const dub=episode && choices.find(t=>t!==season && t!==episode && !/^\d+p$/i.test(t));
    const enabled=Array.from(video.audioTracks||[]).find(t=>t.enabled);
    const voice = label('voice','.vjs-audio-button [aria-checked=true] .vjs-menu-item-text') ||
      label('translation','select[name*="dub" i],select[name*="audio" i]') ||
      dub || clean(enabled?.label || enabled?.language);
    const title=clean(video.title || (container || videos.length===1 ? document.title : ''));
    const fromTitle = word => title.match(new RegExp('(?:^|[ (–-])(\\d{1,4})\\s*'+word+'(?:$|[ ).,-])','i'))?.[1];
    results.push({
      Direct:direct, Playlists:direct ? [] : recent.map(r=>r.name), Stamp:stamp,
      Playing:!video.paused && !video.ended, Ready:video.readyState>0,
      Visible:video.offsetWidth>0 && video.offsetHeight>0 && getComputedStyle(video).visibility!=='hidden',
      Duration:Number.isFinite(video.duration) ? Math.round(video.duration) : 0,
      Height:video.videoHeight, Ad:ad, Title:title,
      Voice:ad ? '' : voice, Episode:ad ? '' : (label('episode') || episode || fromTitle('серия')),
      Season:ad ? '' : (label('season') || season || fromTitle('сезон'))
    });
  }
  return results;
}
