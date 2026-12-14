// Run with node scripts/Test-ChatAppend.cjs; no browser, network, or chat data.
const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '..', 'RustyLlama.App', 'Chat', 'chat.js'), 'utf8');
const start = source.indexOf('let lastSavedRow=');
const end = source.indexOf('// Follow new text', start);
assert.ok(start >= 0 && end > start);

const rows = [];
let oldActionsRemoved = 0, liveRemoved = 0, follow = false;
const messages = {
  scrollTop: 45, scrollHeight: 500,
  replaceChildren() { for (const row of rows) row.parentNode = null; rows.length = 0; },
  append(row) { rows.push(row); },
};
const context = vm.createContext({
  messages, nearBottom: () => follow, welcome: {cloneNode: () => ({welcome:true})}, liveRow: null,
  keepActivityLast() {},
  addMessage(role, content, time, extra) {
    const row = {role, content, extra, parentNode: messages,
      querySelectorAll: () => [{remove() { oldActionsRemoved++; }}]};
    rows.push(row);
    return row;
  },
});
vm.runInContext(source.slice(start, end), context);
context.restoreMessages([{role:'assistant', content:'old'}]);
const old = rows[0];
assert.equal(context.appendSavedMessage({index:2, role:'user', content:'out of order'}), false);
assert.equal(rows.length, 1);
assert.equal(context.appendSavedMessage({index:1, role:'user', content:'question'}), true);
assert.equal(rows[0], old);
assert.equal(oldActionsRemoved, 1);
assert.equal(messages.scrollTop, 45);
context.liveRow = { remove() { liveRemoved++; } };
follow = true;
assert.equal(context.appendSavedMessage({index:2, role:'assistant', content:'answer', truncated:true}), true);
assert.equal(liveRemoved, 1);
assert.equal(rows[2].extra.truncated, true);
assert.equal(messages.scrollTop, messages.scrollHeight);
messages.replaceChildren();
assert.equal(context.appendSavedMessage({index:3, role:'user', content:'stale DOM'}), false);
context.restoreMessages([]);
assert.equal(context.appendSavedMessage({index:0, role:'user', content:'new chat'}), true);
assert.equal(rows.length, 1);
assert.equal(rows[0].content, 'new chat');
console.log('Passed incremental chat append, stream replacement, fallback, and scroll checks.');
