'use strict';
const promptBox=document.getElementById('prompt'),send=document.getElementById('send'),cancel=document.getElementById('cancel'),clear=document.getElementById('clear'),messages=document.getElementById('messages');
const welcome=messages.firstElementChild.cloneNode(true);
let ready=false,busy=false;
function post(data){window.chrome.webview.postMessage(data)}
function applyTheme(theme){for(const key of ['window','surface','raised','text','muted','border','accent','accentText','onAccent'])document.documentElement.style.setProperty('--'+key,theme[key]);document.documentElement.style.colorScheme=theme.dark?'dark':'light';document.documentElement.style.fontFamily='"'+theme.font.replaceAll('"','')+'", "Segoe UI", sans-serif';}
function restoreMessages(items){messages.replaceChildren();if(!items.length)messages.append(welcome.cloneNode(true));for(const item of items){const row=document.createElement('article');row.className='message '+(item.role==='user'?'user':'assistant');const role=document.createElement('div');role.className='role';role.textContent=item.role==='user'?'You':'Local assistant';const bubble=document.createElement('div');bubble.className='bubble';bubble.textContent=item.content;row.append(role,bubble);messages.append(row)}messages.scrollTop=messages.scrollHeight;}
function setReady(value){ready=value;updateControls()}
function setBusy(value){busy=value;updateControls();if(!busy)promptBox.focus()}
function updateControls(){send.disabled=!ready||busy;promptBox.disabled=!ready;cancel.hidden=!busy;send.hidden=busy;clear.disabled=busy;}
function showNotice(text){document.getElementById('notice').textContent=text}
function submit(){const text=promptBox.value.trim();if(!text||!ready||busy)return;showNotice('');promptBox.value='';setBusy(true);post({type:'send',text:text});}
send.addEventListener('click',submit);promptBox.addEventListener('keydown',event=>{if(event.key==='Enter'&&!event.shiftKey&&!event.isComposing){event.preventDefault();submit()}});
cancel.addEventListener('click',()=>post({type:'cancel'}));clear.addEventListener('click',()=>{showNotice('');post({type:'clear'})});updateControls();
