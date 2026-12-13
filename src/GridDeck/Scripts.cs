namespace GridDeck;

/// 注入網頁的小腳本。Google 登入頁（accounts.google.com）一律不碰。
public static class Scripts
{
    const string GoogleGuard = "if(/(^|\\.)accounts\\.google\\.com$/.test(location.hostname))return;";

    /// 載入時自動暫停影片：現在有的、之後才冒出來的 <video>/<audio> 都暫停；
    /// 使用者自己點播放（有真的點擊）就讓它播。
    public const string AutoPause = "(function(){" + GoogleGuard + @"
if(window.__gdAutoPause)return;window.__gdAutoPause=1;
function userActive(){try{return navigator.userActivation&&navigator.userActivation.isActive;}catch(e){return false;}}
function stop(m){try{m.autoplay=false;if(!m.paused&&!userActive())m.pause();}catch(e){}}
function sweep(root){try{(root||document).querySelectorAll('video,audio').forEach(stop);}catch(e){}}
document.addEventListener('play',function(e){var t=e.target;if(t&&(t.tagName==='VIDEO'||t.tagName==='AUDIO')&&!userActive()){try{t.pause();}catch(x){}}},true);
var mo=new MutationObserver(function(ms){for(var i=0;i<ms.length;i++){var a=ms[i].addedNodes;for(var j=0;j<a.length;j++){var n=a[j];if(!n||n.nodeType!==1)continue;if(n.tagName==='VIDEO'||n.tagName==='AUDIO')stop(n);else if(n.querySelectorAll)sweep(n);}}});
function start(){try{mo.observe(document.documentElement,{childList:true,subtree:true});}catch(e){}sweep();}
if(document.documentElement)start();else document.addEventListener('DOMContentLoaded',start);
})();";

    /// 主控台的「暫停影片」按鈕：把頁面（含同網域 iframe）所有影音暫停一次
    public const string PauseAll = "(function(){" + GoogleGuard + @"
function p(d){try{d.querySelectorAll('video,audio').forEach(function(m){try{m.pause();}catch(e){}});d.querySelectorAll('iframe').forEach(function(f){try{if(f.contentDocument)p(f.contentDocument);}catch(e){}});}catch(e){}}
p(document);})();";

    public static string EmptyPage(string name) => $@"<!doctype html><meta charset=utf-8>
<body style=""margin:0;height:100vh;display:flex;align-items:center;justify-content:center;background:#1b1b1b;color:#aaa;font:14px 'Microsoft JhengHei UI',sans-serif;text-align:center"">
<div><div style=""font-size:20px;color:#ddd"">{System.Net.WebUtility.HtmlEncode(name)}</div>
<div style=""margin-top:8px"">這格還沒設定網址。<br>滑鼠移到格子最上面 → ⚙ 設定。</div></div>";
}
