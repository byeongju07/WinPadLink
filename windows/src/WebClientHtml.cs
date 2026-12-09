using System;

namespace WinPadLinkHost
{
    internal static class WebClientHtml
    {
        public static string GetHtml()
        {
            return @"<!DOCTYPE html>
<html lang='ko'>
<head>
<meta charset='utf-8'/>
<meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no'/>
<title>WinPadLink 웹 클라이언트</title>
<style>
*{box-sizing:border-box;margin:0;padding:0;-webkit-user-select:none;user-select:none}
body{background:#0f1117;color:#e5e7eb;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;height:100vh;display:flex;flex-direction:column;overflow:hidden}
header{background:#181b24;padding:8px 12px;display:flex;align-items:center;justify-content:space-between;border-bottom:1px solid #2a2f3d;gap:8px}
.tabs{display:flex;gap:6px}
button{background:#262b38;color:#e5e7eb;border:1px solid #374151;padding:6px 12px;border-radius:8px;font-size:13px;cursor:pointer}
button.active{background:#3b82f6;border-color:#60a5fa;color:#fff;font-weight:600}
#status{font-size:12px;color:#9ca3af}
main{flex:1;position:relative;display:flex;align-items:center;justify-content:center;overflow:hidden}
.panel{display:none;width:100%;height:100%}
.panel.active{display:flex;flex-direction:column;align-items:center;justify-content:center}
#screenImg{max-width:100%;max-height:100%;object-fit:contain;background:#000;touch-action:none}
#trackpad{width:94%;height:62%;background:#181b24;border:2px dashed #374151;border-radius:16px;display:flex;align-items:center;justify-content:center;color:#6b7280;touch-action:none;margin-bottom:10px}
.row{display:flex;gap:6px;flex-wrap:wrap;justify-content:center;padding:6px;width:94%}
input[type=text],textarea{background:#181b24;color:#fff;border:1px solid #374151;border-radius:8px;padding:8px;font-size:14px;-webkit-user-select:text;user-select:text}
textarea{width:94%;height:45%;margin-bottom:10px}
</style>
</head>
<body>
<header>
  <div class='tabs'>
    <button class='active' onclick='showTab(0,this)'>듀얼 모니터</button>
    <button onclick='showTab(1,this)'>트랙패드/키보드</button>
    <button onclick='showTab(2,this)'>클립보드</button>
  </div>
  <div id='status'>연결 중...</div>
</header>
<main>
  <div class='panel active' id='tab0'>
    <img id='screenImg' alt='Windows 화면 수신 대기 중...'/>
  </div>
  <div class='panel' id='tab1'>
    <div id='trackpad'>여기를 터치해 마우스 이동 / 탭 클릭</div>
    <div class='row'>
      <button onclick=""sendBtn('left','click')"">좌클릭</button>
      <button onclick=""sendBtn('right','click')"">우클릭</button>
      <button onclick='sendVk(27)'>ESC</button>
      <button onclick='sendVk(91)'>Win</button>
      <button onclick='sendVk(21)'>한/영</button>
      <button onclick='sendVk(8)'>⌫</button>
      <button onclick='sendVk(13)'>Enter</button>
    </div>
    <div class='row'>
      <input id='kbInput' type='text' placeholder='PC로 입력할 텍스트 (한글/영문)...' style='flex:1'/>
      <button class='active' onclick='sendKbText()'>전송</button>
    </div>
  </div>
  <div class='panel' id='tab2'>
    <textarea id='clipBox' placeholder='클립보드 텍스트...'></textarea>
    <div class='row'>
      <button class='active' onclick='pushClip()'>Windows 클립보드로 보내기</button>
    </div>
  </div>
</main>
<script>
let ws, lastUrl = null;
const img = document.getElementById('screenImg');
const st = document.getElementById('status');
function showTab(idx, btn){
  document.querySelectorAll('header .tabs button').forEach(b=>b.classList.remove('active'));
  btn.classList.add('active');
  document.querySelectorAll('.panel').forEach((p,i)=>p.classList.toggle('active', i===idx));
}
function connect(){
  ws = new WebSocket('ws://' + location.host + '/ws');
  ws.binaryType = 'arraybuffer';
  ws.onopen = ()=>{ st.textContent = '연결됨'; };
  ws.onclose = ()=>{ st.textContent = '재연결 대기...'; setTimeout(connect, 1500); };
  ws.onmessage = (e)=>{
    if (typeof e.data === 'string'){
      const m = JSON.parse(e.data);
      if (m.type === 'clipboard_text') document.getElementById('clipBox').value = m.text || '';
    } else {
      const bytes = new Uint8Array(e.data);
      if (bytes.length > 1 && bytes[0] === 1){
        const blob = new Blob([bytes.subarray(1)], {type:'image/jpeg'});
        const url = URL.createObjectURL(blob);
        img.src = url;
        if (lastUrl) URL.revokeObjectURL(lastUrl);
        lastUrl = url;
      }
    }
  };
}
function send(o){ if (ws && ws.readyState===1) ws.send(JSON.stringify(o)); }
function sendBtn(b,a){ send({type:'mouse_btn',button:b,action:a}); }
function sendVk(vk){ send({type:'key_vk',vk:vk,action:'tap'}); }
function sendKbText(){ const el=document.getElementById('kbInput'); if(el.value){ send({type:'key_text',text:el.value}); el.value=''; } }
function pushClip(){ send({type:'clipboard_text',text:document.getElementById('clipBox').value}); }
img.addEventListener('pointerdown', (e)=>{
  const r = img.getBoundingClientRect();
  const x = (e.clientX - r.left)/r.width, y = (e.clientY - r.top)/r.height;
  send({type:'mouse_abs',x:x,y:y});
  send({type:'mouse_btn',button:e.button===2?'right':'left',action:'down'});
});
img.addEventListener('pointermove', (e)=>{
  if (e.buttons){
    const r = img.getBoundingClientRect();
    send({type:'mouse_abs',x:(e.clientX-r.left)/r.width,y:(e.clientY-r.top)/r.height});
  }
});
img.addEventListener('pointerup', ()=>send({type:'mouse_btn',button:'left',action:'up'}));
let tpX=0, tpY=0, moved=false;
const tp = document.getElementById('trackpad');
tp.addEventListener('touchstart',(e)=>{ tpX=e.touches[0].clientX; tpY=e.touches[0].clientY; moved=false; });
tp.addEventListener('touchmove',(e)=>{
  e.preventDefault();
  const dx = Math.round((e.touches[0].clientX - tpX)*1.8);
  const dy = Math.round((e.touches[0].clientY - tpY)*1.8);
  if (Math.abs(dx)>1 || Math.abs(dy)>1){ moved=true; send({type:'mouse_rel',dx:dx,dy:dy}); tpX=e.touches[0].clientX; tpY=e.touches[0].clientY; }
},{passive:false});
tp.addEventListener('touchend',()=>{ if(!moved) sendBtn('left','click'); });
connect();
</script>
</body>
</html>";
        }
    }
}
