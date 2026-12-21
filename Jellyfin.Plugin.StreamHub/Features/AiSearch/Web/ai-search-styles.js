    // --------------------------------------------------------------- styles ---

    var ACCENT = '#00a4dc';

    var CSS =
    '.ais-fab{position:fixed;right:24px;bottom:24px;z-index:1000;width:48px;height:48px;cursor:pointer;' +
      'border:1px solid rgba(255,255,255,.14);color:' + ACCENT + ';background:#15171b;' +
      'display:flex;align-items:center;justify-content:center;transition:border-color .15s,background .15s,transform .12s}' +
    '.ais-fab:hover{border-color:' + ACCENT + ';background:#191c21;transform:translateY(-1px)}' +
    '.ais-fab .ais-ic{width:22px;height:22px}' +
    '.dashboardDocument .ais-fab{display:none}' +

    '.ais-overlay{position:fixed;inset:0;z-index:1001;background:rgba(0,0,0,.58);overscroll-behavior:contain;' +
      'display:flex;align-items:flex-start;justify-content:center;padding:9vh 16px 24px}' +

    '.ais-panel{--acc:' + ACCENT + ';width:100%;max-width:580px;max-height:82vh;display:flex;flex-direction:column;position:relative;' +
      'color:#e9ecf0;-webkit-font-smoothing:antialiased;background:#15171b;' +
      'border:1px solid rgba(255,255,255,.13);' +
      'box-shadow:0 32px 64px -20px rgba(0,0,0,.85),inset 0 1px 0 rgba(255,255,255,.05);' +
      'overflow:hidden;animation:ais-in .16s ease-out}' +

    '.ais-head{display:flex;align-items:center;gap:11px;padding:14px 15px;border-bottom:1px solid rgba(255,255,255,.09)}' +
    '.ais-brand{display:flex;align-items:center;gap:10px}' +
    '.ais-mark{width:26px;height:26px;display:flex;align-items:center;justify-content:center;color:' + ACCENT + ';' +
      'background:rgba(0,164,220,.13);border:1px solid rgba(0,164,220,.3)}' +
    '.ais-mark .ais-ic{width:15px;height:15px}' +
    '.ais-ttl{font-size:14.5px;font-weight:600;letter-spacing:-.01em;color:#f2f4f6}' +
    '.ais-spacer{flex:1}' +
    '.ais-icbtn{width:28px;height:28px;border:1px solid transparent;cursor:pointer;background:transparent;color:#868d97;' +
      'display:flex;align-items:center;justify-content:center;transition:background .13s,color .13s,border-color .13s}' +
    '.ais-icbtn:hover{background:rgba(255,255,255,.06);border-color:rgba(255,255,255,.1);color:#eef1f4}' +
    '.ais-icbtn .ais-ic{width:17px;height:17px}' +

    '.ais-body{padding:15px;overflow-y:auto;overscroll-behavior:contain;display:flex;flex-direction:column;gap:15px}' +
    '.ais-body::-webkit-scrollbar{width:10px}' +
    '.ais-body::-webkit-scrollbar-thumb{background:rgba(255,255,255,.1);border:3px solid transparent;background-clip:content-box}' +
    '.ais-composer{min-height:42px;flex:0 0 auto}' +
    '.ais-content{flex:0 0 auto}' +

    '.ais-actions{display:flex;gap:8px}' +
    '.ais-pill{flex:1;min-width:0;height:42px;border:1px solid rgba(255,255,255,.13);background:transparent;' +
      'color:#cbd0d6;font-size:13.5px;font-weight:500;letter-spacing:-.01em;display:flex;align-items:center;justify-content:center;gap:8px;cursor:pointer;' +
      'transition:background .14s,border-color .14s,color .14s,flex-grow .3s ease,flex-basis .3s ease,opacity .22s ease,padding .22s ease,margin .22s ease}' +
    '.ais-pill:hover{background:rgba(255,255,255,.05);border-color:rgba(255,255,255,.22);color:#eef1f4}' +
    '.ais-pill:active{background:rgba(255,255,255,.08)}' +
    '.ais-pill .ais-ic{width:17px;height:17px;opacity:.72}' +
    '.ais-pill.primary{background:' + ACCENT + ';border-color:' + ACCENT + ';color:#fff;font-weight:600}' +
    '.ais-pill.primary:hover{background:#0fb0e8;border-color:#0fb0e8;color:#fff}' +
    '.ais-pill.primary .ais-ic{opacity:1}' +
    '.ais-pill .lbl{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}' +
    '.ais-actions.exp .ais-pill:not([data-a="surprise"]){flex-grow:0;flex-basis:0;max-width:0;opacity:0;padding:0;margin:0;border-color:transparent;pointer-events:none;overflow:hidden}' +
    '.ais-actions.exp .ais-pill[data-a="surprise"]{flex-grow:1}' +
    '.ais-surprisebar{display:flex;align-items:center;justify-content:space-between;gap:14px;flex-wrap:wrap;margin-top:0;padding-top:0;' +
      'max-height:0;opacity:0;overflow:hidden;transition:max-height .26s ease,opacity .2s ease,margin-top .26s ease,padding-top .26s ease}' +
    '.ais-surprisebar.show{max-height:80px;opacity:1;margin-top:11px;padding-top:11px;border-top:1px solid rgba(255,255,255,.08)}' +

    '.ais-inputwrap{display:flex;align-items:center;gap:8px;min-height:44px;padding:5px 5px 5px 14px;background:transparent;' +
      'border:1px solid rgba(255,255,255,.16);transform-origin:left center;animation:ais-expand .22s ease-out}' +
    '.ais-inputwrap:focus-within{border-color:' + ACCENT + '}' +
    '.ais-badge2{font-size:11px;font-weight:600;color:' + ACCENT + ';background:rgba(0,164,220,.13);border:1px solid rgba(0,164,220,.3);padding:3px 8px;white-space:nowrap;align-self:center}' +
    '.ais-input{flex:1;min-width:0;background:transparent;border:none;outline:none;color:#f2f4f6;font-size:14.5px;letter-spacing:-.01em;' +
      'font-family:inherit;line-height:20px;height:20px;max-height:40px;padding:0;margin:0;resize:none;overflow-y:auto;overscroll-behavior:contain;display:block}' +
    '.ais-input::placeholder{color:#6a707a}' +
    '.ais-help{height:32px;flex:none;padding:0 12px;border:1px solid rgba(255,255,255,.14);cursor:pointer;background:transparent;' +
      'color:#c2c8cf;font-size:12.5px;font-weight:500;display:flex;align-items:center;gap:6px;white-space:nowrap;transition:background .14s,border-color .14s,color .14s}' +
    '.ais-help:hover{background:rgba(255,255,255,.05);border-color:rgba(255,255,255,.22);color:#eef1f4}' +
    '.ais-help .ais-ic{width:15px;height:15px;opacity:.7}' +
    '.ais-submit{width:34px;height:34px;flex:none;border:1px solid ' + ACCENT + ';cursor:pointer;color:#fff;background:' + ACCENT + ';' +
      'display:flex;align-items:center;justify-content:center;transition:background .14s}' +
    '.ais-submit:hover{background:#0fb0e8}' +
    '.ais-submit .ais-ic{width:17px;height:17px}' +

    '.ais-prefs{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap;padding:9px 1px 0}' +
    '.ais-scopebar{display:flex;margin-bottom:11px}' +
    '.ais-seg{display:inline-flex;border:1px solid rgba(255,255,255,.13)}' +
    '.ais-segbtn{background:transparent;border:none;cursor:pointer;color:#868d97;font-size:12px;font-weight:500;letter-spacing:-.01em;padding:6px 14px;transition:background .14s,color .14s}' +
    '.ais-segbtn + .ais-segbtn{border-left:1px solid rgba(255,255,255,.13)}' +
    '.ais-segbtn:hover{color:#dfe3e8}' +
    '.ais-segbtn.sel{background:rgba(0,164,220,.16);color:#84d6f2}' +
    '.ais-pref{display:inline-flex;align-items:center;gap:8px;background:none;border:none;cursor:pointer;color:#767c86;font-size:11.5px;letter-spacing:-.01em;padding:2px}' +
    '.ais-pref:hover{color:#aeb4bd}' +
    '.ais-switch{position:relative;width:28px;height:15px;flex:none;background:rgba(255,255,255,.11);transition:background .16s}' +
    '.ais-switch::after{content:"";position:absolute;top:2px;left:2px;width:11px;height:11px;background:#8a9099;transition:transform .16s,background .16s}' +
    '.ais-pref[data-on="1"] .ais-switch{background:rgba(0,164,220,.28)}' +
    '.ais-pref[data-on="1"] .ais-switch::after{transform:translateX(13px);background:' + ACCENT + '}' +
    '.ais-pref[data-on="1"]{color:#aeb4bd}' +

    '.ais-sectlbl{font-size:10.5px;font-weight:600;letter-spacing:.11em;text-transform:uppercase;color:#5b616b;margin:0 1px 7px}' +

    '.ais-list{display:flex;flex-direction:column;border:1px solid rgba(255,255,255,.1)}' +
    '.ais-row{display:flex;align-items:center;gap:11px;padding:7px 11px;cursor:pointer;transition:background .13s}' +
    '.ais-row + .ais-row{border-top:1px solid rgba(255,255,255,.07)}' +
    '.ais-row:hover{background:rgba(255,255,255,.045)}' +
    '.ais-row:hover .ais-chev{color:#9098a2;transform:translateX(2px)}' +
    '.ais-rowwrap{position:relative;overflow:hidden;background:#15171b}' +
    '.ais-rowwrap + .ais-rowwrap{border-top:1px solid rgba(255,255,255,.07)}' +
    '.ais-rowwrap .ais-row{position:relative;z-index:1;background:#15171b;transition:transform .22s ease,background .13s;touch-action:pan-x pan-y}' +
    '.ais-rowwrap .ais-row + .ais-row{border-top:none}' +
    '.ais-rowdel{position:absolute;top:0;left:0;bottom:0;width:30px;border:none;background:transparent;color:#565c66;' +
      'display:flex;align-items:center;justify-content:center;cursor:pointer;opacity:0;pointer-events:none;transition:opacity .16s,color .13s;z-index:2}' +
    '.ais-rowdel .ais-ic{width:13px;height:13px}' +
    '.ais-rowdel:hover{color:#f08a8a}' +
    '@media (hover:hover){.ais-rowwrap:hover .ais-rowdel{opacity:1;pointer-events:auto}' +
      '.ais-rowwrap:hover .ais-row{transform:translateX(28px)}}' +
    '.ais-thumbs{display:flex;flex:none}' +
    '.ais-thumbs img,.ais-thumbs .ph{width:25px;height:37px;object-fit:cover;background:#20242b;' +
      'box-shadow:0 0 0 1px rgba(0,0,0,.6);margin-left:-13px}' +
    '.ais-thumbs img:first-child,.ais-thumbs .ph:first-child{margin-left:0}' +
    '.ais-exmark{width:26px;height:26px;flex:none;display:flex;align-items:center;justify-content:center;background:rgba(255,255,255,.05);color:#8a9099}' +
    '.ais-exmark .ais-ic{width:15px;height:15px}' +
    '.ais-rowtxt{flex:1;min-width:0}' +
    '.ais-rowq{font-size:13px;font-weight:500;letter-spacing:-.01em;color:#e9ecf0;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}' +
    '.ais-rowmeta{font-size:11px;color:#6a707a;margin-top:1px;display:flex;align-items:center;gap:5px}' +
    '.ais-rowmeta .ais-ic{width:11px;height:11px}' +
    '.ais-chev{flex:none;color:#4a505a;display:flex;transition:color .13s,transform .13s}' +
    '.ais-chev .ais-ic{width:15px;height:15px}' +
    '.ais-clear{background:none;border:none;color:#565c66;font-size:11.5px;cursor:pointer;padding:5px 3px;transition:color .14s}' +
    '.ais-clear:hover{color:#c2c8cf}' +

    '.ais-empty{padding:6px 2px 0}' +
    '.ais-empty h4{margin:0 0 4px;font-size:14.5px;font-weight:600;letter-spacing:-.01em;color:#eef1f4}' +
    '.ais-empty p{margin:0;font-size:12.5px;line-height:1.5;color:#7c828c;max-width:42ch}' +

    '.ais-loading{display:flex;align-items:center;gap:12px;padding:20px 3px}' +
    '.ais-spin{width:17px;height:17px;flex:none;border:2px solid rgba(255,255,255,.14);border-top-color:' + ACCENT + ';border-radius:50%;animation:ais-spin .7s linear infinite}' +
    '.ais-loadtxt{font-size:13.5px;letter-spacing:-.01em;color:#c6ccd3}' +

    '.ais-answer{font-size:14px;line-height:1.55;letter-spacing:-.01em;color:#dde1e7;margin:0 1px}' +
    '.ais-savebar{display:flex;align-items:center;gap:8px;height:42px;padding:0 5px 0 13px;background:transparent;border:1px solid rgba(255,255,255,.16)}' +
    '.ais-savebar input{flex:1;min-width:0;background:transparent;border:none;outline:none;color:#f2f4f6;font-size:14px;letter-spacing:-.01em}' +
    '.ais-savebar input::placeholder{color:#6a707a}' +
    '.ais-savebtn{height:32px;padding:0 14px;border:1px solid ' + ACCENT + ';cursor:pointer;color:#fff;font-size:12.5px;font-weight:600;' +
      'background:' + ACCENT + ';display:flex;align-items:center;gap:6px;white-space:nowrap;transition:background .14s}' +
    '.ais-savebtn:hover{background:#0fb0e8}.ais-savebtn:disabled{opacity:.55;cursor:default}' +
    '.ais-savebtn .ais-ic{width:15px;height:15px}' +

    '.ais-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(108px,1fr));gap:15px}' +
    '.ais-card{cursor:pointer}' +
    '.ais-poster{width:100%;aspect-ratio:2/3;object-fit:cover;display:block;background:#20242b;' +
      'box-shadow:0 0 0 1px rgba(255,255,255,.07);transition:box-shadow .15s,transform .15s}' +
    '.ais-card:hover .ais-poster{transform:translateY(-3px);box-shadow:0 0 0 1px ' + ACCENT + '}' +
    '.ais-cardname{font-size:12.5px;font-weight:600;letter-spacing:-.01em;margin-top:8px;color:#eef1f4;line-height:1.25}' +
    '.ais-cardyear{font-size:11.5px;color:#6a707a;margin-top:1px}' +
    '.ais-cardreason{font-size:11.5px;color:#9aa0a9;margin-top:5px;line-height:1.42}' +

    '.ais-footer{display:flex;flex-wrap:wrap;justify-content:center;gap:8px;padding:2px 0}' +
    '.ais-ghost{height:34px;padding:0 16px;border:1px solid rgba(255,255,255,.14);cursor:pointer;background:transparent;' +
      'color:#c6ccd3;font-size:12.5px;font-weight:500;display:inline-flex;align-items:center;gap:7px;transition:background .14s,border-color .14s,color .14s}' +
    '.ais-ghost:hover{background:rgba(255,255,255,.05);border-color:rgba(255,255,255,.22);color:#eef1f4}' +
    '.ais-ghost .ais-ic{width:15px;height:15px;opacity:.8}' +

    '.ais-quiz{display:flex;flex-direction:column;gap:15px}' +
    '.ais-refine{font-size:11px;font-weight:600;letter-spacing:.08em;text-transform:uppercase;color:#7d8794;margin:0 1px}' +
    '.ais-preparing{display:flex;align-items:center;gap:11px;padding:14px 3px;font-size:13.5px;color:#c6ccd3}' +
    '.ais-q label{display:block;font-size:13px;font-weight:600;letter-spacing:-.01em;color:#e2e6eb;margin:0 1px 8px}' +
    '.ais-chips{display:flex;flex-wrap:wrap;gap:7px}' +
    '.ais-chip{padding:7px 13px;border:1px solid rgba(255,255,255,.14);background:transparent;' +
      'color:#c6ccd3;font-size:12.5px;cursor:pointer;transition:background .14s,border-color .14s,color .14s}' +
    '.ais-chip:hover{background:rgba(255,255,255,.05);border-color:rgba(255,255,255,.22)}' +
    '.ais-chip.sel{background:rgba(0,164,220,.16);border-color:' + ACCENT + ';color:#84d6f2}' +

    '.ais-err{color:#f08a8a;font-size:13.5px;padding:14px 1px}' +
    '.ais-toast{position:absolute;left:50%;bottom:15px;transform:translateX(-50%);background:#1c1f24;' +
      'border:1px solid rgba(255,255,255,.14);color:#eef1f4;font-size:12.5px;font-weight:500;padding:9px 14px;' +
      'display:flex;align-items:center;gap:8px;box-shadow:0 12px 30px -12px rgba(0,0,0,.8);z-index:3}' +
    '.ais-toast .ais-ic{width:14px;height:14px;color:' + ACCENT + '}' +

    '@keyframes ais-in{from{transform:translateY(10px)}to{transform:none}}' +
    '@keyframes ais-expand{from{transform:scaleX(.72)}to{transform:scaleX(1)}}' +
    '@keyframes ais-spin{to{transform:rotate(360deg)}}' +
    '@media (max-width:640px){.ais-helptxt{display:none}.ais-help{padding:0 9px}}' +

    // The AI Search row under Jellyfin's own search results.
    // Own class name: the popup's history list already uses .ais-row.
    '.ais-airow{display:block;width:100%;clear:both;margin:4px 0 18px}' +
    '.ais-nobanner{display:flex;align-items:center;gap:10px;margin:12px 3.3% 6px;padding:12px 16px;background:rgba(0,164,220,.12);border:1px solid rgba(0,164,220,.32);border-radius:6px;color:#eaf6fc;font-size:13.5px;font-weight:500}' +
    '.ais-nobanner .ais-ic{width:18px;height:18px;color:' + ACCENT + ';flex:none}' +
    '.ais-progress-wrap{margin:6px 3.3% 10px;display:flex;flex-direction:column;gap:6px}' +
    '.ais-progress-bar{height:3px;background:rgba(255,255,255,.08);overflow:hidden;position:relative;border-radius:2px}' +
    '.ais-progress-fill{position:absolute;top:0;left:0;bottom:0;width:40%;background:' + ACCENT + ';animation:ais-indeterminate 1.4s infinite ease-in-out;border-radius:2px}' +
    '.ais-progress-label{font-size:12px;color:#8f969f}' +
    '@keyframes ais-indeterminate{0%{left:-40%;width:40%}50%{left:30%;width:60%}100%{left:100%;width:40%}}' +
    '.ais-airow .sectionTitle{margin-top:.6em}' +
    '.ais-rowtitle{display:flex;align-items:center;gap:8px;flex-wrap:wrap}' +
    '.ais-rowtitle .ais-ic{width:18px;height:18px;color:' + ACCENT + '}' +
    '.ais-rowsub{font-size:13px;font-weight:400;color:#8f969f;letter-spacing:0}' +
    '.ais-rscroll{display:flex;gap:16px;overflow-x:auto;overscroll-behavior-x:contain;padding:6px 3.3% 14px;scrollbar-width:thin}' +
    '.ais-rcard{flex:none;width:150px;cursor:pointer;color:inherit}' +
    '.ais-rcard.wide{width:252px}' +
    '.ais-rimg{position:relative;width:100%;aspect-ratio:2/3;background:#20242b center/cover no-repeat;' +
      'box-shadow:0 0 0 1px rgba(255,255,255,.07);transition:box-shadow .15s,transform .15s}' +
    '.ais-rcard.wide .ais-rimg{aspect-ratio:16/9}' +
    '.ais-rimg.ais-noimg{display:flex;align-items:center;justify-content:center;background:#181c22;color:' + ACCENT + '}' +
    '.ais-rimg.ais-noimg .ais-ic{width:28px;height:28px;opacity:.7}' +
    '.ais-rcard:hover .ais-rimg,.ais-rcard:focus .ais-rimg{transform:translateY(-3px);box-shadow:0 0 0 2px ' + ACCENT + '}' +
    // Every text slot has a fixed height, so a card never changes size when
    // its reason arrives, and the row never pushes the page around.
    '.ais-rname{font-size:13px;font-weight:600;margin-top:8px;line-height:17px;height:17px;color:#eef1f4;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}' +
    '.ais-rmeta{font-size:11.5px;color:#7d848e;margin-top:1px;line-height:15px;height:15px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}' +
    '.ais-rwhy{display:flex;gap:5px;align-items:flex-start;font-size:12px;line-height:16px;height:48px;color:#84d6f2;margin-top:6px;overflow:hidden}' +
    '.ais-rwhy .ais-ic{width:12px;height:12px;flex:none;margin-top:2px}' +
    '.ais-rwhy span{display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden;transition:opacity .25s}' +
    '.ais-rsnip{font-size:11.5px;line-height:16px;height:48px;color:#8f969f;margin-top:4px;display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden}' +
    '.ais-rcard.sk{cursor:default}' +
    '.ais-rcard.sk .ais-rimg{animation:ais-pulse 1.4s ease-in-out infinite}' +
    '.ais-rcard.sk .ais-rname,.ais-rcard.sk .ais-rmeta{background:#20242b;width:70%}' +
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

