const api=window.gifStudioDesktop;const $=id=>document.getElementById(id);let video=null,audio=null,output=null,running=false;
function refresh(){ $('video').textContent=video||'선택 안 됨';$('audio').textContent=audio||'선택 안 됨';$('output').textContent=output||'선택 안 됨';$('run').disabled=running||!(video&&audio&&output); }
$('probe').onclick=async()=>{const r=await api.probe();$('status').textContent=r.ok?'연결됨':'연결 실패';$('log').textContent=r.detail||'결과 없음';};
$('videoBtn').onclick=async()=>{video=await api.pickVideo()||video;refresh();};
$('audioBtn').onclick=async()=>{audio=await api.pickAudio()||audio;refresh();};
$('saveBtn').onclick=async()=>{output=await api.chooseOutput()||output;refresh();};
api.onProgress(line=>{$('log').textContent=($('log').textContent+'\n'+line).slice(-5000);$('log').scrollTop=$('log').scrollHeight;});
$('run').onclick=async()=>{running=true;refresh();$('show').hidden=true;$('log').textContent='합성 중...';try{const r=await api.mux({video,audio,output,offset:$('offset').value,speed:$('speed').value});$('log').textContent+='\n'+(r.ok?'완료: '+r.output:'실패: '+r.detail);if(r.ok)$('show').hidden=false;}catch(e){$('log').textContent+='\n오류: '+e.message;}finally{running=false;refresh();}};
$('show').onclick=()=>api.showOutput(output);
