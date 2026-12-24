    // --------------------------------------------------------------- styles ---

    var CSS =
    ':root{' +
      'color-scheme:light dark;' +
      '--ais-accent:var(--faserf-accent,AccentColor);' +
      '--ais-accent-hover:color-mix(in srgb,var(--ais-accent) 88%,white);' +
      '--ais-accent-soft:color-mix(in srgb,var(--ais-accent) 14%,transparent);' +
      '--ais-accent-mid:color-mix(in srgb,var(--ais-accent) 28%,transparent);' +
      '--ais-accent-text:var(--faserf-accent-text,var(--ais-accent));' +
      '--ais-bg:var(--faserf-surface,Canvas);' +
      '--ais-bg-hover:var(--faserf-surface-2,ButtonFace);' +
      '--ais-text:var(--faserf-text,CanvasText);' +
      '--ais-muted:var(--faserf-text-muted,GrayText);' +
      '--ais-border:var(--faserf-border,color-mix(in srgb,CanvasText 16%,transparent));' +
      '--ais-border-soft:color-mix(in srgb,var(--ais-text) 8%,transparent);' +
      '--ais-on-accent:var(--faserf-on-accent,white);' +
      '--ais-err:var(--faserf-err,crimson);' +
      '--ais-overlay:var(--faserf-overlay,color-mix(in srgb,black 58%,transparent));' +
      '--ais-shadow:var(--faserf-shadow-4,0 32px 64px -20px color-mix(in srgb,black 70%,transparent));' +
    '}' +
    '.ais-fab{position:fixed;right:24px;bottom:24px;z-index:1000;width:48px;height:48px;cursor:pointer;' +
      'border:1px solid var(--ais-border);color:var(--ais-accent);background:var(--ais-bg);' +
      'display:flex;align-items:center;justify-content:center;transition:border-color .15s,background .15s,transform .12s}' +
    '.ais-fab:hover{border-color:var(--ais-accent);background:var(--ais-bg-hover);transform:translateY(-1px)}' +
    '.ais-fab .ais-ic{width:22px;height:22px}' +
    '.dashboardDocument .ais-fab{display:none}' +

    '.ais-overlay{position:fixed;inset:0;z-index:1001;background:var(--ais-overlay);overscroll-behavior:contain;' +
      'display:flex;align-items:flex-start;justify-content:center;padding:9vh 16px 24px}' +

    '.ais-panel{--acc:var(--ais-accent);width:100%;max-width:580px;max-height:82vh;display:flex;flex-direction:column;position:relative;' +
      'color:var(--ais-text);-webkit-font-smoothing:antialiased;background:var(--ais-bg);' +
      'border:1px solid var(--ais-border);box-shadow:var(--ais-shadow);' +
      'overflow:hidden;animation:ais-in .16s ease-out}' +

    '.ais-head{display:flex;align-items:center;gap:11px;padding:14px 15px;border-bottom:1px solid var(--ais-border-soft)}' +
    '.ais-brand{display:flex;align-items:center;gap:10px}' +
    '.ais-mark{width:26px;height:26px;display:flex;align-items:center;justify-content:center;color:var(--ais-accent);' +
      'background:var(--ais-accent-soft);border:1px solid var(--ais-accent-mid)}' +
    '.ais-mark .ais-ic{width:15px;height:15px}' +
    '.ais-ttl{font-size:14.5px;font-weight:600;letter-spacing:-.01em;color:var(--ais-text)}' +
    '.ais-spacer{flex:1}' +
    '.ais-icbtn{width:28px;height:28px;border:1px solid transparent;cursor:pointer;background:transparent;color:var(--ais-muted);' +
      'display:flex;align-items:center;justify-content:center;transition:background .13s,color .13s,border-color .13s}' +
    '.ais-icbtn:hover{background:var(--ais-border-soft);border-color:var(--ais-border);color:var(--ais-text)}' +
    '.ais-icbtn .ais-ic{width:17px;height:17px}' +

    '.ais-body{padding:15px;overflow-y:auto;overscroll-behavior:contain;display:flex;flex-direction:column;gap:15px}' +
    '.ais-body::-webkit-scrollbar{width:10px}' +
    '.ais-body::-webkit-scrollbar-thumb{background:var(--ais-border);border:3px solid transparent;background-clip:content-box}' +
    '.ais-composer{min-height:42px;flex:0 0 auto}' +
    '.ais-content{flex:0 0 auto}' +

    '.ais-actions{display:flex;gap:8px}' +
    '.ais-pill{flex:1;min-width:0;height:42px;border:1px solid var(--ais-border);background:transparent;' +
      'color:var(--ais-text);font-size:13.5px;font-weight:500;letter-spacing:-.01em;display:flex;align-items:center;justify-content:center;gap:8px;cursor:pointer;' +
      'transition:background .14s,border-color .14s,color .14s,flex-grow .3s ease,flex-basis .3s ease,opacity .22s ease,padding .22s ease,margin .22s ease}' +
    '.ais-pill:hover{background:var(--ais-border-soft);border-color:var(--ais-border);color:var(--ais-text)}' +
    '.ais-pill:active{background:var(--ais-bg-hover)}' +
    '.ais-pill .ais-ic{width:17px;height:17px;opacity:.72}' +
    '.ais-pill.primary{background:var(--ais-accent);border-color:var(--ais-accent);color:var(--ais-on-accent);font-weight:600}' +
    '.ais-pill.primary:hover{background:var(--ais-accent-hover);border-color:var(--ais-accent-hover);color:var(--ais-on-accent)}' +
    '.ais-pill.primary .ais-ic{opacity:1}' +
    '.ais-pill .lbl{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}' +
    '.ais-actions.exp .ais-pill:not([data-a="surprise"]){flex-grow:0;flex-basis:0;max-width:0;opacity:0;padding:0;margin:0;border-color:transparent;pointer-events:none;overflow:hidden}' +
    '.ais-actions.exp .ais-pill[data-a="surprise"]{flex-grow:1}' +
    '.ais-surprisebar{display:flex;align-items:center;justify-content:space-between;gap:14px;flex-wrap:wrap;margin-top:0;padding-top:0;' +
      'max-height:0;opacity:0;overflow:hidden;transition:max-height .26s ease,opacity .2s ease,margin-top .26s ease,padding-top .26s ease}' +
    '.ais-surprisebar.show{max-height:80px;opacity:1;margin-top:11px;padding-top:11px;border-top:1px solid var(--ais-border-soft)}' +

    '.ais-inputwrap{display:flex;align-items:center;gap:8px;min-height:44px;padding:5px 5px 5px 14px;background:transparent;' +
      'border:1px solid var(--ais-border);transform-origin:left center;animation:ais-expand .22s ease-out}' +
    '.ais-inputwrap:focus-within{border-color:var(--ais-accent)}' +
    '.ais-badge2{font-size:11px;font-weight:600;color:var(--ais-accent-text);background:var(--ais-accent-soft);border:1px solid var(--ais-accent-mid);padding:3px 8px;white-space:nowrap;align-self:center}' +
    '.ais-input{flex:1;min-width:0;background:transparent;border:none;outline:none;color:var(--ais-text);font-size:14.5px;letter-spacing:-.01em;' +
      'font-family:inherit;line-height:20px;height:20px;max-height:40px;padding:0;margin:0;resize:none;overflow-y:auto;overscroll-behavior:contain;display:block}' +
    '.ais-input::placeholder{color:var(--ais-muted)}' +
    '.ais-help{height:32px;flex:none;padding:0 12px;border:1px solid var(--ais-border);cursor:pointer;background:transparent;' +
      'color:var(--ais-text);font-size:12.5px;font-weight:500;display:flex;align-items:center;gap:6px;white-space:nowrap;transition:background .14s,border-color .14s,color .14s}' +
    '.ais-help:hover{background:var(--ais-border-soft);border-color:var(--ais-border);color:var(--ais-text)}' +
    '.ais-help .ais-ic{width:15px;height:15px;opacity:.7}' +
    '.ais-submit{width:34px;height:34px;flex:none;border:1px solid var(--ais-accent);cursor:pointer;color:var(--ais-on-accent);background:var(--ais-accent);' +
      'display:flex;align-items:center;justify-content:center;transition:background .14s}' +
    '.ais-submit:hover{background:var(--ais-accent-hover)}' +
    '.ais-submit .ais-ic{width:17px;height:17px}' +

    '.ais-prefs{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;padding:9px 1px 0}' +
    '.ais-scopebar{display:flex;margin-bottom:11px}' +
    '.ais-seg{display:inline-flex;border:1px solid var(--ais-border)}' +
    '.ais-segbtn{background:transparent;border:none;cursor:pointer;color:var(--ais-muted);font-size:12px;font-weight:500;letter-spacing:-.01em;padding:6px 14px;transition:background .14s,color .14s}' +
    '.ais-segbtn + .ais-segbtn{border-left:1px solid var(--ais-border)}' +
    '.ais-segbtn:hover{color:var(--ais-text)}' +
    '.ais-segbtn.sel{background:var(--ais-accent-soft);color:var(--ais-accent-text)}' +
    '.ais-pref{display:inline-flex;align-items:center;gap:8px;background:none;border:none;cursor:pointer;color:var(--ais-muted);font-size:11.5px;letter-spacing:-.01em;padding:2px}' +
    '.ais-pref:hover{color:var(--ais-text)}' +
    '.ais-switch{position:relative;width:28px;height:15px;flex:none;background:var(--ais-border);transition:background .16s}' +
    '.ais-switch::after{content:"";position:absolute;top:2px;left:2px;width:11px;height:11px;background:var(--ais-muted);transition:transform .16s,background .16s}' +
    '.ais-pref[data-on="1"] .ais-switch{background:var(--ais-accent-mid)}' +
    '.ais-pref[data-on="1"] .ais-switch::after{transform:translateX(13px);background:var(--ais-accent)}' +
    '.ais-pref[data-on="1"]{color:var(--ais-text)}' +

    '.ais-sectlbl{font-size:10.5px;font-weight:600;letter-spacing:.11em;text-transform:uppercase;color:var(--ais-muted);margin:0 1px 7px}' +

    '.ais-list{display:flex;flex-direction:column;border:1px solid var(--ais-border)}' +
    '.ais-row{display:flex;align-items:center;gap:11px;padding:7px 11px;cursor:pointer;transition:background .13s}' +
    '.ais-row + .ais-row{border-top:1px solid var(--ais-border-soft)}' +
    '.ais-row:hover{background:var(--ais-border-soft)}' +
    '.ais-row:hover .ais-chev{color:var(--ais-text);transform:translateX(2px)}' +
    '.ais-rowwrap{position:relative;overflow:hidden;background:var(--ais-bg)}' +
    '.ais-rowwrap + .ais-rowwrap{border-top:1px solid var(--ais-border-soft)}' +
    '.ais-rowwrap .ais-row{position:relative;z-index:1;background:var(--ais-bg);transition:transform .22s ease,background .13s;touch-action:pan-x pan-y}' +
    '.ais-rowwrap .ais-row + .ais-row{border-top:none}' +
    '.ais-rowdel{position:absolute;top:0;left:0;bottom:0;width:30px;border:none;background:transparent;color:var(--ais-muted);' +
      'display:flex;align-items:center;justify-content:center;cursor:pointer;opacity:0;pointer-events:none;transition:opacity .16s,color .13s;z-index:2}' +
    '.ais-rowdel .ais-ic{width:13px;height:13px}' +
    '.ais-rowdel:hover{color:var(--ais-err)}' +
    '@media (hover:hover){.ais-rowwrap:hover .ais-rowdel{opacity:1;pointer-events:auto}' +
      '.ais-rowwrap:hover .ais-row{transform:translateX(28px)}}' +
    '.ais-thumbs{display:flex;flex:none}' +
    '.ais-thumbs img,.ais-thumbs .ph{width:25px;height:37px;object-fit:cover;background:var(--ais-bg-hover);' +
      'box-shadow:0 0 0 1px var(--ais-border-soft);margin-left:-13px}' +
    '.ais-thumbs img:first-child,.ais-thumbs .ph:first-child{margin-left:0}' +
    '.ais-exmark{width:26px;height:26px;flex:none;display:flex;align-items:center;justify-content:center;background:var(--ais-border-soft);color:var(--ais-muted)}' +
    '.ais-exmark .ais-ic{width:15px;height:15px}' +
    '.ais-rowtxt{flex:1;min-width:0}' +
    '.ais-rowq{font-size:13px;font-weight:500;letter-spacing:-.01em;color:var(--ais-text);white-space:nowrap;overflow:hidden;text-overflow:ellipsis}' +
    '.ais-rowmeta{font-size:11px;color:var(--ais-muted);margin-top:1px;display:flex;align-items:center;gap:5px}' +
    '.ais-rowmeta .ais-ic{width:11px;height:11px}' +
    '.ais-chev{flex:none;color:var(--ais-muted);display:flex;transition:color .13s,transform .13s}' +
    '.ais-chev .ais-ic{width:15px;height:15px}' +
    '.ais-clear{background:none;border:none;color:var(--ais-muted);font-size:11.5px;cursor:pointer;padding:5px 3px;transition:color .14s}' +
    '.ais-clear:hover{color:var(--ais-text)}' +

    '.ais-empty{padding:6px 2px 0}' +
    '.ais-empty h4{margin:0 0 4px;font-size:14.5px;font-weight:600;letter-spacing:-.01em;color:var(--ais-text)}' +
    '.ais-empty p{margin:0;font-size:12.5px;line-height:1.5;color:var(--ais-muted);max-width:42ch}' +

    '.ais-loading{display:flex;align-items:center;gap:12px;padding:20px 3px}' +
    '.ais-spin{width:17px;height:17px;flex:none;border:2px solid var(--ais-border);border-top-color:var(--ais-accent);border-radius:50%;animation:ais-spin .7s linear infinite}' +
    '.ais-loadtxt{font-size:13.5px;letter-spacing:-.01em;color:var(--ais-text)}' +

    '.ais-answer{font-size:14px;line-height:1.55;letter-spacing:-.01em;color:var(--ais-text);margin:0 1px}' +
    '.ais-savebar{display:flex;align-items:center;gap:8px;height:42px;padding:0 5px 0 13px;background:transparent;border:1px solid var(--ais-border)}' +
    '.ais-savebar input{flex:1;min-width:0;background:transparent;border:none;outline:none;color:var(--ais-text);font-size:14px;letter-spacing:-.01em}' +
    '.ais-savebar input::placeholder{color:var(--ais-muted)}' +
    '.ais-savebtn{height:32px;padding:0 14px;border:1px solid var(--ais-accent);cursor:pointer;color:var(--ais-on-accent);font-size:12.5px;font-weight:600;' +
      'background:var(--ais-accent);display:flex;align-items:center;gap:6px;white-space:nowrap;transition:background .14s}' +
    '.ais-savebtn:hover{background:var(--ais-accent-hover)}.ais-savebtn:disabled{opacity:.55;cursor:default}' +
    '.ais-savebtn .ais-ic{width:15px;height:15px}' +

    '.ais-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(108px,1fr));gap:15px}' +
    '.ais-card{cursor:pointer}' +
    '.ais-poster{width:100%;aspect-ratio:2/3;object-fit:cover;display:block;background:var(--ais-bg-hover);' +
      'box-shadow:0 0 0 1px var(--ais-border-soft);transition:box-shadow .15s,transform .15s}' +
    '.ais-card:hover .ais-poster{transform:translateY(-3px);box-shadow:0 0 0 1px var(--ais-accent)}' +
    '.ais-cardname{font-size:12.5px;font-weight:600;letter-spacing:-.01em;margin-top:8px;color:var(--ais-text);line-height:1.25}' +
    '.ais-cardyear{font-size:11.5px;color:var(--ais-muted);margin-top:1px;font-variant-numeric:tabular-nums}' +
    '.ais-cardreason{font-size:11.5px;color:var(--ais-muted);margin-top:5px;line-height:1.42}' +

    '.ais-footer{display:flex;flex-wrap:wrap;justify-content:center;gap:8px;padding:2px 0}' +
    '.ais-ghost{height:34px;padding:0 16px;border:1px solid var(--ais-border);cursor:pointer;background:transparent;' +
      'color:var(--ais-text);font-size:12.5px;font-weight:500;display:inline-flex;align-items:center;gap:7px;transition:background .14s,border-color .14s,color .14s}' +
    '.ais-ghost:hover{background:var(--ais-border-soft);border-color:var(--ais-border);color:var(--ais-text)}' +
    '.ais-ghost .ais-ic{width:15px;height:15px;opacity:.8}' +

    '.ais-quiz{display:flex;flex-direction:column;gap:15px}' +
    '.ais-refine{font-size:11px;font-weight:600;letter-spacing:.08em;text-transform:uppercase;color:var(--ais-muted);margin:0 1px}' +
    '.ais-preparing{display:flex;align-items:center;gap:11px;padding:14px 3px;font-size:13.5px;color:var(--ais-text)}' +
    '.ais-q label{display:block;font-size:13px;font-weight:600;letter-spacing:-.01em;color:var(--ais-text);margin:0 1px 8px}' +
    '.ais-chips{display:flex;flex-wrap:wrap;gap:7px}' +
    '.ais-chip{padding:7px 13px;border:1px solid var(--ais-border);background:transparent;' +
      'color:var(--ais-text);font-size:12.5px;cursor:pointer;transition:background .14s,border-color .14s,color .14s}' +
    '.ais-chip:hover{background:var(--ais-border-soft);border-color:var(--ais-border)}' +
    '.ais-chip.sel{background:var(--ais-accent-soft);border-color:var(--ais-accent);color:var(--ais-accent-text)}' +

    '.ais-err{color:var(--ais-err);font-size:13.5px;padding:14px 1px}' +
    '.ais-toast{position:absolute;left:50%;bottom:15px;transform:translateX(-50%);background:var(--ais-bg-hover);' +
      'border:1px solid var(--ais-border);color:var(--ais-text);font-size:12.5px;font-weight:500;padding:9px 14px;' +
      'display:flex;align-items:center;gap:8px;box-shadow:var(--ais-shadow);z-index:3}' +
    '.ais-toast .ais-ic{width:14px;height:14px;color:var(--ais-accent)}' +

    '@keyframes ais-in{from{transform:translateY(10px)}to{transform:none}}' +
    '@keyframes ais-expand{from{transform:scaleX(.72)}to{transform:scaleX(1)}}' +
    '@keyframes ais-spin{to{transform:rotate(360deg)}}' +
    '@media (max-width:640px){.ais-helptxt{display:none}.ais-help{padding:0 9px}.ais-pill,.ais-chip,.ais-ghost{min-height:44px}}' +

    '.ais-airow{display:block;width:100%;clear:both;margin:4px 0 18px}' +
    '.ais-nobanner{display:flex;align-items:center;gap:10px;margin:12px 3.3% 6px;padding:12px 16px;background:var(--ais-accent-soft);border:1px solid var(--ais-accent-mid);border-radius:6px;color:var(--ais-text);font-size:13.5px;font-weight:500}' +
    '.ais-nobanner .ais-ic{width:18px;height:18px;color:var(--ais-accent);flex:none}' +
    '.ais-progress-wrap{margin:6px 3.3% 10px;display:flex;flex-direction:column;gap:6px}' +
    '.ais-progress-bar{height:3px;background:var(--ais-border-soft);overflow:hidden;position:relative;border-radius:2px}' +
    '.ais-progress-fill{position:absolute;top:0;left:0;bottom:0;width:40%;background:var(--ais-accent);animation:ais-indeterminate 1.4s infinite ease-in-out;border-radius:2px}' +
    '.ais-progress-label{font-size:12px;color:var(--ais-muted)}' +
    '@keyframes ais-indeterminate{0%{left:-40%;width:40%}50%{left:30%;width:60%}100%{left:100%;width:40%}}' +
    '.ais-airow .sectionTitle{margin-top:.6em}' +
    '.ais-rowtitle{display:flex;align-items:center;gap:8px;flex-wrap:wrap}' +
    '.ais-rowtitle .ais-ic{width:18px;height:18px;color:var(--ais-accent)}' +
    '.ais-rowsub{font-size:13px;font-weight:400;color:var(--ais-muted);letter-spacing:0}' +
    '.ais-rscroll{display:flex;gap:16px;overflow-x:auto;overscroll-behavior-x:contain;padding:6px 3.3% 14px;scrollbar-width:thin}' +
    '.ais-rcard{flex:none;width:150px;cursor:pointer;color:inherit}' +
    '.ais-rcard.wide{width:252px}' +
    '.ais-rimg{position:relative;width:100%;aspect-ratio:2/3;background:var(--ais-bg-hover) center/cover no-repeat;' +
      'box-shadow:0 0 0 1px var(--ais-border-soft);transition:box-shadow .15s,transform .15s}' +
    '.ais-rcard.wide .ais-rimg{aspect-ratio:16/9}' +
    '.ais-rimg.ais-noimg{display:flex;align-items:center;justify-content:center;background:var(--ais-bg-hover);color:var(--ais-accent)}' +
    '.ais-rimg.ais-noimg .ais-ic{width:28px;height:28px;opacity:.7}' +
    '.ais-rcard:hover .ais-rimg,.ais-rcard:focus .ais-rimg{transform:translateY(-3px);box-shadow:0 0 0 2px var(--ais-accent)}' +
    '.ais-rcard:focus-visible,.ais-fab:focus-visible,.ais-pill:focus-visible,.ais-chip:focus-visible,.ais-ghost:focus-visible,.ais-icbtn:focus-visible,.ais-submit:focus-visible{outline:2px solid var(--faserf-focus-ring,var(--ais-accent));outline-offset:2px}' +
    '.ais-rname{font-size:13px;font-weight:600;margin-top:8px;line-height:17px;height:17px;color:var(--ais-text);overflow:hidden;text-overflow:ellipsis;white-space:nowrap}' +
    '.ais-rmeta{font-size:11.5px;color:var(--ais-muted);margin-top:1px;line-height:15px;height:15px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-variant-numeric:tabular-nums}' +
    '.ais-rwhy{display:flex;gap:5px;align-items:flex-start;font-size:12px;line-height:16px;height:48px;color:var(--ais-accent-text);margin-top:6px;overflow:hidden}' +
    '.ais-rwhy .ais-ic{width:12px;height:12px;flex:none;margin-top:2px}' +
    '.ais-rwhy span{display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden;transition:opacity .25s}' +
    '.ais-rsnip{font-size:11.5px;line-height:16px;height:48px;color:var(--ais-muted);margin-top:4px;display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden}' +
    '.ais-rcard.sk{cursor:default}' +
    '.ais-rcard.sk .ais-rimg{animation:ais-pulse 1.4s ease-in-out infinite}' +
    '.ais-rcard.sk .ais-rname,.ais-rcard.sk .ais-rmeta{background:var(--ais-bg-hover);width:70%}' +
    '.ais-rcard.sk .ais-rmeta{width:45%}' +
    '@keyframes ais-pulse{50%{opacity:.55}}' +
    '@media (prefers-reduced-motion:reduce){.ais-panel,.ais-inputwrap{animation:none!important}.ais-spin{animation-duration:1.2s}}';

    function injectStyles() {
        if (document.getElementById('ais-styles')) { return; }
        var s = document.createElement('style');
        s.id = 'ais-styles';
        s.textContent = CSS;
        document.head.appendChild(s);
    }
