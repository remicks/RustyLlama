'use strict';
const promptBox=document.getElementById('prompt'),send=document.getElementById('send'),cancel=document.getElementById('cancel'),messages=document.getElementById('messages');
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
  if(note)note.textContent='Enter to send · Shift+Enter new line · Esc stops · Ctrl+N new chat · '+(p.saveHistory?'chats are saved on this PC':'chat is not saved');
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
// Formatted replies. Built only from DOM nodes and textContent (never HTML strings), so model output can't inject markup.
function inline(parent,text,depth){
  depth=depth||0;
  const pattern=/`([^`\n]+)`|\*\*([^*\n]+?)\*\*|__([^_\n]+?)__|\*([^*\s][^*\n]*?)\*|(?<![\w])_([^_\s][^_\n]*?)_(?![\w])|\[([^\]\n]+)\]\(([^)\s]+)\)/g;
  let last=0;
  for(const m of text.matchAll(pattern)){
    parent.append(document.createTextNode(text.slice(last,m.index)));
    let node;
    if(m[1]!==undefined){node=document.createElement('code');node.className='inline';node.textContent=m[1];}
    else if(m[2]!==undefined||m[3]!==undefined){node=document.createElement('strong');if(depth<4)inline(node,m[2]??m[3],depth+1);else node.textContent=m[2]??m[3];}
    else if(m[4]!==undefined||m[5]!==undefined){node=document.createElement('em');if(depth<4)inline(node,m[4]??m[5],depth+1);else node.textContent=m[4]??m[5];}
    else{node=document.createElement('span');node.className='link';node.textContent=m[6];node.title=m[7];const url=document.createElement('span');url.className='url';url.textContent=' ('+m[7]+')';node.append(url);}
    parent.append(node);last=m.index+m[0].length;
  }
  parent.append(document.createTextNode(text.slice(last)));
}
const listItem=/^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$/;
const tableRule=/^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$/;
function cells(line){let t=line.trim();if(t.startsWith('|'))t=t.slice(1);if(t.endsWith('|'))t=t.slice(0,-1);return t.split('|').map(c=>c.trim());}
function renderMarkdown(target,text,depth=0){
  const lines=text.split(/\r?\n/);let i=0,para=[];
  const flush=()=>{if(!para.length)return;const p=document.createElement('p');inline(p,para.join('\n'));target.append(p);para=[];};
  while(i<lines.length){
    const line=lines[i];let m;
    if(!line.trim()){flush();i++;continue;}
    if((m=/^\s{0,3}(#{1,6})\s+(.*?)(?:\s+#+)?\s*$/.exec(line))){flush();const h=document.createElement('h'+Math.min(6,m[1].length+2));inline(h,m[2]);target.append(h);i++;continue;}
    if(/^\s{0,3}([-*_])(\s*\1){2,}\s*$/.test(line)){flush();target.append(document.createElement('hr'));i++;continue;}
    if(/^\s{0,3}>/.test(line)){
      flush();const quote=document.createElement('blockquote');const body=[];
      while(i<lines.length&&/^\s{0,3}>/.test(lines[i])){body.push(lines[i].replace(/^\s{0,3}>\s?/,''));i++;}
      // Nesting is capped like lists and inline styles, so a reply full of '>' can't overflow the stack.
      if(depth<4)renderMarkdown(quote,body.join('\n'),depth+1);else inline(quote,body.join('\n'));target.append(quote);continue;
    }
    if(line.includes('|')&&i+1<lines.length&&tableRule.test(lines[i+1])){
      flush();const wrap=document.createElement('div');wrap.className='table-wrap';const table=document.createElement('table');
      const head=document.createElement('thead'),hr=document.createElement('tr');
      for(const c of cells(line)){const th=document.createElement('th');inline(th,c);hr.append(th);}
      head.append(hr);table.append(head);const tbody=document.createElement('tbody');i+=2;
      while(i<lines.length&&lines[i].includes('|')&&lines[i].trim()){const tr=document.createElement('tr');for(const c of cells(lines[i])){const td=document.createElement('td');inline(td,c);tr.append(td);}tbody.append(tr);i++;}
      table.append(tbody);wrap.append(table);target.append(wrap);continue;
    }
    if((m=listItem.exec(line))&&m[1].length<4){
      flush();
      const make=marker=>{const ordered=/\d/.test(marker),list=document.createElement(ordered?'ol':'ul');if(ordered){const n=parseInt(marker,10);if(n>1)list.start=n;}return list;};
      const root=make(m[2]),stack=[{list:root,indent:m[1].length,ordered:/\d/.test(m[2])}];let item=null;
      while(i<lines.length){
        const l=lines[i],x=listItem.exec(l);
        if(x){
          const indent=x[1].replace(/\t/g,'    ').length,ordered=/\d/.test(x[2]);
          if(indent<=stack[0].indent&&ordered!==stack[0].ordered)break; // a different kind of list starts here
          while(stack.length>1&&indent<stack[stack.length-1].indent)stack.pop();
          let top=stack[stack.length-1];
          if(indent>=top.indent+2&&item&&stack.length<4){const sub=make(x[2]);item.append(sub);top={list:sub,indent:indent,ordered:ordered};stack.push(top);}
          item=document.createElement('li');inline(item,x[3]);top.list.append(item);i++;continue;
        }
        if(item&&l.trim()&&/^\s{2,}\S/.test(l)){item.append(document.createTextNode('\n'));inline(item,l.trim());i++;continue;}
        break;
      }
      target.append(root);continue;
    }
    para.push(line);i++;
  }
  flush();
}
function renderContent(bubble,text){bubble.replaceChildren();appendContent(bubble,text);}
function appendContent(bubble,text){
  const fence=/^```([^\r\n`]*)\r?\n/gm;let cursor=0,match;
  while((match=fence.exec(text))!==null){
    renderMarkdown(bubble,text.slice(cursor,match.index));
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
  renderMarkdown(bubble,text.slice(cursor));
}
function clock(value){const d=value?new Date(value):new Date();return isNaN(d)?'':d.toLocaleTimeString([], {hour:'2-digit',minute:'2-digit'});}
function setHeader(row){
  // Compact (IRC) style shows "[12:04] <you>"; other styles show the plain name and time.
  const irc=view.style==='compact',name=row.querySelector('.name'),time=row.querySelector('time');
  const base=row.classList.contains('user')?'You':(row.dataset.model||view.assistantName);
  name.textContent=irc?'<'+(row.classList.contains('user')?'you':base)+'>':base;
  time.textContent=irc?'['+row.dataset.clock+']':row.dataset.clock;
}
function button(text,title,action,idleOnly){const b=document.createElement('button');b.type='button';b.className='action'+(idleOnly?' when-idle':'');b.textContent=text;b.title=title;b.addEventListener('click',action);return b;}
function run(type){if(!ready||busy)return;showNotice('');setBusy(true);post({type:type});}
function addMessage(role,text,time,extra){
  extra=extra||{};
  const user=role==='user',previous=messages.lastElementChild;
  const row=document.createElement('article');row.className='message '+(user?'user':'assistant');row.dataset.clock=clock(time);if(!user&&extra.model)row.dataset.model=String(extra.model).slice(0,60);
  if(Number.isInteger(extra.index)){row.dataset.index=String(extra.index);if(extra.index===editing)row.classList.add('editing');}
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
  if(Number.isInteger(extra.index))actions.append(button('Fork','Create a separate chat ending here',()=>post({type:'fork',index:extra.index}),true));
  if(user&&Number.isInteger(extra.index))actions.append(button('Edit','Edit this message and send it again',()=>post({type:'edit',index:extra.index}),true));
  const tailAction=(label,title,handler)=>{const b=button(label,title,handler,true);b.dataset.tailAction='true';actions.append(b);};
  if(!user&&extra.last&&extra.truncated)tailAction('Continue','Ask the model to carry on where this reply stopped',()=>run('continue'));
  if(!user&&extra.last&&Number.isInteger(extra.index))tailAction('Regenerate','Answer your last message again (replaces this reply)',()=>run('regenerate'));
  actions.append(button('Remember','Save something from this message to Memory',()=>post({type:'remember',text:row.rawText})));
  if(!user)actions.append(button('Use as image prompt','Send this reply to Images',()=>post({type:'imagePrompt',text:row.rawText})));
  const files=fileChips(extra.files||[]);
  content.append(header);if(files)content.append(files);content.append(bubble,actions);row.append(avatar,content);setHeader(row);
  messages.append(row);keepActivityLast();return row;
}
function benchmarkSyntheticRender(text){
  const start=performance.now(),probe=document.createElement('div');
  probe.style.cssText='position:fixed;left:-2000px;top:0;width:640px;pointer-events:none;visibility:hidden';
  document.body.append(probe);
  try{renderContent(probe,text);probe.getBoundingClientRect();return performance.now()-start;}
  finally{probe.remove();}
}
let lastSavedRow=null,savedMessageCount=0;
function restoreMessages(items){
  const follow=nearBottom(),top=messages.scrollTop;
  liveRow=null;messages.replaceChildren();if(!items.length)messages.append(welcome.cloneNode(true));
  lastSavedRow=null;savedMessageCount=items.length;
  items.forEach((item,i)=>lastSavedRow=addMessage(item.role,item.content,item.time,{model:item.model,usage:item.usage,files:item.files,index:i,truncated:item.truncated===true,last:i===items.length-1}));
  keepActivityLast();messages.scrollTop=follow?messages.scrollHeight:top;
}
function appendSavedMessage(item){
  if(item.index!==savedMessageCount || (savedMessageCount && lastSavedRow?.parentNode!==messages))return false;
  const follow=nearBottom(),top=messages.scrollTop;
  if(liveRow){liveRow.remove();liveRow=null;}
  if(!savedMessageCount)messages.replaceChildren();
  lastSavedRow?.querySelectorAll('[data-tail-action]').forEach(b=>b.remove());
  lastSavedRow=addMessage(item.role,item.content,item.time,{model:item.model,usage:item.usage,files:item.files,index:item.index,truncated:item.truncated===true,last:true});
  savedMessageCount++;
  messages.scrollTop=follow?messages.scrollHeight:top;
  return true;
}
// Follow new text only while the reader is at the bottom, so scrolling up to read isn't pulled back down.
function nearBottom(){return messages.scrollHeight-messages.scrollTop-messages.clientHeight<80;}
// Where the finished part of a streaming reply ends: the last blank line outside a code fence. Markdown before it renders
// the same on its own (blank lines end paragraphs, lists, quotes and tables), so it is drawn once and never again.
function settledEnd(text,from){
  let end=from,inFence=false,pos=from;
  while(true){
    const nl=text.indexOf('\n',pos);if(nl<0)break; // the last line may still be growing
    const line=text.slice(pos,nl).replace(/\r$/,'');
    if(inFence){if(/^```\s*$/.test(line))inFence=false;}
    else if(/^```[^`]*$/.test(line))inFence=true;
    else if(!line.trim())end=pos;
    pos=nl+1;
  }
  return end;
}
// Streaming: only the unfinished tail of the reply is redrawn on each update, so long replies don't re-render from the top.
function updateAssistant(text){
  const follow=nearBottom();
  if(!liveRow){liveRow=addMessage('assistant','');liveRow.settled='';liveRow.settledNodes=0;}
  const bubble=liveRow.querySelector('.bubble');liveRow.rawText=text;
  if(!text.startsWith(liveRow.settled)){bubble.replaceChildren();liveRow.settled='';liveRow.settledNodes=0;}
  while(bubble.childNodes.length>liveRow.settledNodes)bubble.lastChild.remove();
  const end=settledEnd(text,liveRow.settled.length);
  if(end>liveRow.settled.length){appendContent(bubble,text.slice(liveRow.settled.length,end));liveRow.settled=text.slice(0,end);liveRow.settledNodes=bubble.childNodes.length;}
  appendContent(bubble,text.slice(end));
  if(follow)messages.scrollTop=messages.scrollHeight;
}
let editing=-1;
function setEditing(index){
  editing=Number.isInteger(index)?index:-1;document.body.classList.toggle('editing-mode',editing>=0);
  for(const row of messages.querySelectorAll('.message'))row.classList.toggle('editing',editing>=0&&row.dataset.index===String(editing));
  if(editing>=0){promptBox.focus();promptBox.setSelectionRange(promptBox.value.length,promptBox.value.length);}
}
function setDraft(text){if(promptBox.value!==text)promptBox.value=text;}
function acceptDraft(text){if(promptBox.value.trim()===text){promptBox.value='';post({type:'draft',text:''});}}
function setReady(value){ready=value;updateControls()}
function setBusy(value){busy=value;document.body.classList.toggle('busy',busy);updateControls();if(!busy&&document.hasFocus())promptBox.focus()}
function updateControls(){send.disabled=!ready||busy;promptBox.disabled=false;cancel.hidden=!busy;send.hidden=busy;}
function showNotice(text){document.getElementById('notice').textContent=text}
function submit(){const text=promptBox.value.trim();if(!text&&!pending.length||!ready||busy)return;showNotice('');setBusy(true);post({type:'send',text:text});}
promptBox.addEventListener('input',()=>post({type:'draft',text:promptBox.value}));
send.addEventListener('click',submit);promptBox.addEventListener('keydown',event=>{if(event.key==='Enter'&&!event.shiftKey&&!event.isComposing){event.preventDefault();submit()}});
cancel.addEventListener('click',()=>post({type:'cancel'}));updateControls();
// Esc stops a reply (or leaves edit mode); Ctrl+N starts a new chat.
document.addEventListener('keydown',event=>{
  if(event.key==='Escape'&&!event.isComposing){
    if(busy){event.preventDefault();post({type:'cancel'});}
    else if(editing>=0){event.preventDefault();post({type:'cancelEdit'});}
  }else if((event.ctrlKey||event.metaKey)&&!event.shiftKey&&!event.altKey&&event.key.toLowerCase()==='n'){
    event.preventDefault();if(!busy){showNotice('');post({type:'clear'});}
  }
});
applyChatView(view);
// Working status under the conversation (like "Writing · 52 tok/s · 12s"), driven by the app while a reply is in progress.
const activity=document.getElementById('activity');
// Screen readers hear only a change of phase (and a reminder every 30 s), not the elapsed time ticking twice a second.
const activityAnnounce=document.getElementById('activity-announce');let announcedLabel='',announcedAt=0;
function announceActivity(label,elapsed){
  const now=Date.now();
  if(label===announcedLabel&&now-announcedAt<30000)return;
  activityAnnounce.textContent=label===announcedLabel&&elapsed?label+', '+elapsed:label;
  announcedLabel=label;announcedAt=now;
}
function setActivity(state){
  if(!state){activity.hidden=true;announcedLabel='';activityAnnounce.textContent='';return;}
  announceActivity(String(state.label||'Working'),state.elapsed?String(state.elapsed):'');
  activity.querySelector('.activity-label').textContent=String(state.label||'Working');
  activity.querySelector('.activity-detail').textContent=state.detail?String(state.detail):'';
  activity.querySelector('.activity-time').textContent=state.elapsed?String(state.elapsed):'';
  activity.dataset.phase=String(state.phase||'thinking');
  const follow=nearBottom();activity.hidden=false;keepActivityLast();if(follow)messages.scrollTop=messages.scrollHeight;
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
    const x=document.createElement('button');x.type='button';x.className='remove';x.textContent='×';x.title='Remove '+f.name;x.setAttribute('aria-label','Remove '+f.name);x.addEventListener('click',()=>post({type:'removeAttachment',index:i}));
    chip.append(x);box.append(chip);
  });
  box.hidden=pending.length===0;
}
document.getElementById('attach').addEventListener('click',()=>post({type:'attach'}));

// Drag and drop or paste files and screenshots. The app checks type and size again; up to 10 files, 20 MB each.
const maxFile=20000000;
function sendFiles(list){
  const files=Array.from(list||[]);if(!files.length)return;
  let room=10-pending.length;const problems=[];
  for(const f of files){
    if(room<=0){problems.push('Up to 10 files can be attached to one message.');break;}
    if(f.size>maxFile){problems.push(f.name+' is larger than 20 MB.');continue;}
    room--;
    let name=f.name||'pasted file';
    if(/^image\.(png|jpe?g|gif|webp)$/i.test(name)){const d=new Date(),pad=n=>String(n).padStart(2,'0');name='Screenshot '+d.getFullYear()+'-'+pad(d.getMonth()+1)+'-'+pad(d.getDate())+' '+pad(d.getHours())+pad(d.getMinutes())+pad(d.getSeconds())+name.slice(name.lastIndexOf('.'));}
    const reader=new FileReader();
    reader.onload=()=>{const url=String(reader.result),comma=url.indexOf(',');post({type:'dropFile',name:name,data:comma>=0?url.slice(comma+1):''});};
    reader.onerror=()=>showNotice(name+" couldn't be read.");
    reader.readAsDataURL(f);
  }
  if(problems.length)showNotice(problems.join('\n'));
}
const hasFiles=e=>e.dataTransfer&&Array.from(e.dataTransfer.types||[]).includes('Files');
document.addEventListener('dragover',e=>{if(!hasFiles(e))return;e.preventDefault();e.dataTransfer.dropEffect='copy';document.body.classList.add('dropping');});
document.addEventListener('dragleave',e=>{if(!e.relatedTarget)document.body.classList.remove('dropping');});
document.addEventListener('drop',e=>{e.preventDefault();document.body.classList.remove('dropping');if(hasFiles(e))sendFiles(e.dataTransfer.files);});
promptBox.addEventListener('paste',e=>{
  const data=e.clipboardData;if(!data||!data.files||!data.files.length)return;
  if(data.getData('text/plain'))return; // pasting text (even from Office, which adds a picture of it) stays text
  e.preventDefault();sendFiles(data.files);
});
