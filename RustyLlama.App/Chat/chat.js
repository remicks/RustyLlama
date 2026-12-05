'use strict';
const promptBox=document.getElementById('prompt'),send=document.getElementById('send'),cancel=document.getElementById('cancel'),clear=document.getElementById('clear'),messages=document.getElementById('messages');
const welcome=messages.firstElementChild.cloneNode(true);
let ready=false,busy=false,liveRow=null;
const view={style:'bubbles',timestamps:true,avatars:true,density:'comfortable',assistantName:'Local assistant'};
const styles=['bubbles','discord','classic','compact'];
function post(data){window.chrome.webview.postMessage(data)}
function applyTheme(theme){for(const key of ['window','surface','raised','text','muted','border','accent','accentText','onAccent'])document.documentElement.style.setProperty('--'+key,theme[key]);document.documentElement.style.colorScheme=theme.dark?'dark':'light';document.documentElement.style.fontFamily='"'+theme.font.replaceAll('"','')+'", "Segoe UI", sans-serif';}
function applyChatView(options){
  view.style=styles.includes(options.style)?options.style:'bubbles';
  view.timestamps=options.timestamps!==false;view.avatars=options.avatars!==false;
  view.density=options.density==='compact'?'compact':'comfortable';
  view.assistantName=String(options.assistantName||'Local assistant').slice(0,60);
  const body=document.body;body.dataset.style=view.style;
  body.classList.toggle('no-time',!view.timestamps);body.classList.toggle('no-avatar',!view.avatars);body.classList.toggle('dense',view.density==='compact');
  for(const row of messages.querySelectorAll('.message.assistant .name'))row.textContent=view.assistantName;
  for(const row of messages.querySelectorAll('.message'))setHeader(row);
  if(options.privacy)applyPrivacy(options.privacy);
}
// Where messages go and whether the chat is saved. Driven by the app, so the page never claims "local" while a cloud model is chosen.
function applyPrivacy(p){
  const where=p.destination==='cloud'?'Your messages are sent to '+String(p.provider||'a cloud provider').slice(0,40)+' using your API key.':
    p.destination==='server'?'Your messages are sent to the local server you connected, '+String(p.provider||'').slice(0,80)+'.':'Your messages stay on this PC and go only to your local model.';
  for(const node of [welcome.querySelector('.privacy'),messages.querySelector('#welcome .privacy')])if(node)node.textContent=where;
  const label=p.destination==='cloud'?'Message '+String(p.model||'the cloud model').slice(0,60):p.destination==='server'?'Message your local server':'Message your local model';
  promptBox.placeholder=label+'…';promptBox.setAttribute('aria-label',label);
  const note=document.getElementById('history-note');
  if(note)note.textContent='Enter to send · Shift+Enter for a new line · '+(p.saveHistory?'chats are saved on this PC (turn off in Settings)':'chat is not saved');
}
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
function clock(value){const d=value?new Date(value):new Date();return isNaN(d)?'':d.toLocaleTimeString([], {hour:'2-digit',minute:'2-digit'});}
function setHeader(row){
  // Compact (IRC) style shows "[12:04] <you>"; other styles show the plain name and time.
  const irc=view.style==='compact',name=row.querySelector('.name'),time=row.querySelector('time');
  const base=row.classList.contains('user')?'You':(row.dataset.model||view.assistantName);
  name.textContent=irc?'<'+(row.classList.contains('user')?'you':base)+'>':base;
  time.textContent=irc?'['+row.dataset.clock+']':row.dataset.clock;
}
function button(text,title,action){const b=document.createElement('button');b.type='button';b.className='action';b.textContent=text;b.title=title;b.addEventListener('click',action);return b;}
function addMessage(role,text,time,extra){
  extra=extra||{};
  const user=role==='user',previous=messages.lastElementChild;
  const row=document.createElement('article');row.className='message '+(user?'user':'assistant');row.dataset.clock=clock(time);if(!user&&extra.model)row.dataset.model=String(extra.model).slice(0,60);
  if(previous&&previous.classList.contains('message')&&previous.classList.contains(user?'user':'assistant'))row.classList.add('grouped');
  const avatar=document.createElement('div');avatar.className='avatar';avatar.setAttribute('aria-hidden','true');
  if(user)avatar.textContent='You';else{const img=document.createElement('img');img.src='llama.png';img.alt='';avatar.append(img);}
  const content=document.createElement('div');content.className='content';
  const header=document.createElement('header');const name=document.createElement('span');name.className='name';const stamp=document.createElement('time');header.append(name,stamp);
  if(extra.usage){const u=document.createElement('span');u.className='usage';u.textContent=String(extra.usage);header.append(u);}
  const bubble=document.createElement('div');bubble.className='bubble';
  if(user)bubble.textContent=text;else renderContent(bubble,text);
  row.rawText=text;
  const actions=document.createElement('div');actions.className='actions';
  actions.append(button('Copy','Copy this message',()=>post({type:'copy',text:row.rawText})));
  actions.append(button('Remember','Save something from this message to Memory',()=>post({type:'remember',text:row.rawText})));
  if(!user)actions.append(button('Use as image prompt','Send this reply to the image studio',()=>post({type:'imagePrompt',text:row.rawText})));
  const files=fileChips(extra.files||[]);
  content.append(header);if(files)content.append(files);content.append(bubble,actions);row.append(avatar,content);setHeader(row);
  messages.append(row);keepActivityLast();return row;
}
function restoreMessages(items){liveRow=null;messages.replaceChildren();if(!items.length)messages.append(welcome.cloneNode(true));for(const item of items)addMessage(item.role,item.content,item.time,{model:item.model,usage:item.usage,files:item.files});keepActivityLast();messages.scrollTop=messages.scrollHeight;}
function updateAssistant(text){if(!liveRow)liveRow=addMessage('assistant','');liveRow.rawText=text;renderContent(liveRow.querySelector('.bubble'),text);messages.scrollTop=messages.scrollHeight;}
function setDraft(text){if(promptBox.value!==text)promptBox.value=text;}
function acceptDraft(text){if(promptBox.value.trim()===text){promptBox.value='';post({type:'draft',text:''});}}
function setReady(value){ready=value;updateControls()}
function setBusy(value){busy=value;updateControls();if(!busy&&document.hasFocus())promptBox.focus()}
function updateControls(){send.disabled=!ready||busy;promptBox.disabled=false;cancel.hidden=!busy;send.hidden=busy;clear.disabled=busy;}
function showNotice(text){document.getElementById('notice').textContent=text}
function submit(){const text=promptBox.value.trim();if(!text&&!pending.length||!ready||busy)return;showNotice('');setBusy(true);post({type:'send',text:text});}
promptBox.addEventListener('input',()=>post({type:'draft',text:promptBox.value}));
send.addEventListener('click',submit);promptBox.addEventListener('keydown',event=>{if(event.key==='Enter'&&!event.shiftKey&&!event.isComposing){event.preventDefault();submit()}});
cancel.addEventListener('click',()=>post({type:'cancel'}));clear.addEventListener('click',()=>{showNotice('');post({type:'clear'})});updateControls();
applyChatView(view);
// Working status under the conversation (like "Writing · 52 tok/s · 12s"), driven by the app while a reply is in progress.
const activity=document.getElementById('activity');
function setActivity(state){
  if(!state){activity.hidden=true;return;}
  activity.querySelector('.activity-label').textContent=String(state.label||'Working');
  activity.querySelector('.activity-detail').textContent=state.detail?String(state.detail):'';
  activity.querySelector('.activity-time').textContent=state.elapsed?String(state.elapsed):'';
  activity.dataset.phase=String(state.phase||'thinking');
  activity.hidden=false;keepActivityLast();messages.scrollTop=messages.scrollHeight;
}
function keepActivityLast(){const a=document.getElementById('activity');if(a&&!a.hidden&&messages.lastElementChild!==a)messages.append(a);}

// Attachments: chips for files waiting to be sent, and on sent messages. Names only; file contents never enter the page.
const kinds={image:'🖼',pdf:'📄',text:'📝'};
let pending=[];
function fileChips(list){
  if(!list||!list.length)return null;
  const wrap=document.createElement('div');wrap.className='files';
  for(const f of list){const chip=document.createElement('span');chip.className='file';chip.textContent=(kinds[f.kind]||'📎')+' '+String(f.name).slice(0,80);wrap.append(chip);}
  return wrap;
}
function setAttachments(list){
  pending=Array.isArray(list)?list:[];
  const box=document.getElementById('attachments');box.replaceChildren();
  pending.forEach((f,i)=>{
    const chip=document.createElement('span');chip.className='file pending';
    chip.textContent=(kinds[f.kind]||'📎')+' '+String(f.name).slice(0,60);
    const x=document.createElement('button');x.type='button';x.className='remove';x.textContent='×';x.title='Remove '+f.name;x.addEventListener('click',()=>post({type:'removeAttachment',index:i}));
    chip.append(x);box.append(chip);
  });
  box.hidden=pending.length===0;
}
document.getElementById('attach').addEventListener('click',()=>post({type:'attach'}));
