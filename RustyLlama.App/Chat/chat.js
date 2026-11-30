'use strict';
const promptBox=document.getElementById('prompt'),send=document.getElementById('send'),cancel=document.getElementById('cancel'),clear=document.getElementById('clear'),messages=document.getElementById('messages');
const welcome=messages.firstElementChild.cloneNode(true);
let ready=false,busy=false,liveBubble=null;
function post(data){window.chrome.webview.postMessage(data)}
function applyTheme(theme){for(const key of ['window','surface','raised','text','muted','border','accent','accentText','onAccent'])document.documentElement.style.setProperty('--'+key,theme[key]);document.documentElement.style.colorScheme=theme.dark?'dark':'light';document.documentElement.style.fontFamily='"'+theme.font.replaceAll('"','')+'", "Segoe UI", sans-serif';}
function highlight(code,text){
  if(text.length>100000){code.textContent=text;return;}
  const pattern=/"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\/\/[^\n]*|#[^\n]*|\b(?:using|namespace|class|public|private|internal|static|async|await|return|new|if|else|for|foreach|while|try|catch|finally|throw|var|const|let|function|def|import|from|true|false|null|None|True|False|int|string|bool|void)\b|\b\d+(?:\.\d+)?\b/g;
  let previous=0;
  for(const match of text.matchAll(pattern)){
    code.append(document.createTextNode(text.slice(previous,match.index)));
    const span=document.createElement('span');
    span.className=/^["']/.test(match[0])?'syntax-string':/^(\/\/|#)/.test(match[0])?'syntax-comment':/^\d/.test(match[0])?'syntax-number':'syntax-keyword';
    span.textContent=match[0];code.append(span);previous=match.index+match[0].length;
  }
  code.append(document.createTextNode(text.slice(previous)));
}
function renderContent(bubble,text){
  bubble.replaceChildren();
  const fence=/^```([^\r\n`]*)\r?\n/gm;let cursor=0,match;
  while((match=fence.exec(text))!==null){
    bubble.append(document.createTextNode(text.slice(cursor,match.index)));
    const start=fence.lastIndex,closing=/^```\s*$/gm;closing.lastIndex=start;
    const end=closing.exec(text),source=text.slice(start,end?end.index:text.length);
    const block=document.createElement('section');block.className='code-block';
    const bar=document.createElement('div');bar.className='code-bar';
    const label=document.createElement('span');label.textContent=match[1].trim().slice(0,40)||'Code';
    const copy=document.createElement('button');copy.textContent='Copy code';copy.type='button';copy.addEventListener('click',()=>post({type:'copy',text:source}));
    bar.append(label,copy);const pre=document.createElement('pre'),code=document.createElement('code');
    highlight(code,source);pre.append(code);block.append(bar,pre);bubble.append(block);
    cursor=end?closing.lastIndex:text.length;fence.lastIndex=cursor;if(!end)break;
  }
  bubble.append(document.createTextNode(text.slice(cursor)));
}
function addMessage(role,text){
  const row=document.createElement('article');row.className='message '+(role==='user'?'user':'assistant');
  const label=document.createElement('div');label.className='role';label.textContent=role==='user'?'You':'Local assistant';
  const bubble=document.createElement('div');bubble.className='bubble';
  if(role==='user')bubble.textContent=text;else renderContent(bubble,text);
  row.append(label,bubble);
  if(role!=='user') { const use=document.createElement('button');use.className='image-prompt';use.textContent='Use as image prompt';use.type='button';use.addEventListener('click',()=>post({type:'imagePrompt',text:bubble.textContent}));row.append(use); }
  messages.append(row);return bubble;
}
function restoreMessages(items){liveBubble=null;messages.replaceChildren();if(!items.length)messages.append(welcome.cloneNode(true));for(const item of items)addMessage(item.role,item.content);messages.scrollTop=messages.scrollHeight;}
function updateAssistant(text){if(!liveBubble)liveBubble=addMessage('assistant','');renderContent(liveBubble,text);messages.scrollTop=messages.scrollHeight;}
function setDraft(text){if(promptBox.value!==text)promptBox.value=text;}
function acceptDraft(text){if(promptBox.value.trim()===text){promptBox.value='';post({type:'draft',text:''});}}
function setReady(value){ready=value;updateControls()}
function setBusy(value){busy=value;updateControls();if(!busy&&document.hasFocus())promptBox.focus()}
function updateControls(){send.disabled=!ready||busy;promptBox.disabled=false;cancel.hidden=!busy;send.hidden=busy;clear.disabled=busy;}
function showNotice(text){document.getElementById('notice').textContent=text}
function submit(){const text=promptBox.value.trim();if(!text||!ready||busy)return;showNotice('');setBusy(true);post({type:'send',text:text});}
promptBox.addEventListener('input',()=>post({type:'draft',text:promptBox.value}));
send.addEventListener('click',submit);promptBox.addEventListener('keydown',event=>{if(event.key==='Enter'&&!event.shiftKey&&!event.isComposing){event.preventDefault();submit()}});
cancel.addEventListener('click',()=>post({type:'cancel'}));clear.addEventListener('click',()=>{showNotice('');post({type:'clear'})});updateControls();
