import { Crepe } from '@milkdown/crepe';
import '@milkdown/crepe/theme/common/style.css';
import '@milkdown/crepe/theme/frame-dark.css';
import './editor.css';

// Bridge between the Milkdown editor and the Avalonia host.
//   host -> page : window.pm.load(markdown, baseUrl), window.pm.uploaded(id, url), window.pm.focus(), window.pm.setTheme('light' | 'dark')
//   page -> host : { type: 'ready' | 'changed' | 'save' | 'upload' | 'openLink', ... } as JSON strings

function send(msg) {
  const text = JSON.stringify(msg);
  if (typeof window.invokeCSharpAction === 'function') window.invokeCSharpAction(text);
  else if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(text);
  else console.log('[pm]', text);
}

let crepe = null;
let baseUrl = '';
let version = 0;
let changeTimer = 0;
const pendingUploads = new Map();
let uploadSeq = 0;

const isRelative = (url) => !!url && !/^[a-z][a-z0-9+.-]*:/i.test(url) && !url.startsWith('/') && !url.startsWith('#');

function readAsBase64(file) {
  return new Promise((resolve, reject) => {
    const r = new FileReader();
    r.onload = () => resolve(String(r.result).split(',')[1] || '');
    r.onerror = () => reject(r.error);
    r.readAsDataURL(file);
  });
}

async function create(markdown) {
  const myVersion = ++version;
  if (crepe) { await crepe.destroy(); crepe = null; }
  const root = document.getElementById('app');
  root.innerHTML = '';
  const editor = new Crepe({
    root,
    defaultValue: markdown,
    featureConfigs: {
      [Crepe.Feature.Placeholder]: { text: 'Start writing, or type / for blocks', mode: 'doc' },
      [Crepe.Feature.ImageBlock]: {
        // Images are stored next to the note; show them through the note folder's file:// URL.
        proxyDomURL: (url) => (isRelative(url) && baseUrl ? baseUrl + url : url),
        onUpload: async (file) => {
          const id = String(++uploadSeq);
          const data = await readAsBase64(file);
          return new Promise((resolve) => {
            pendingUploads.set(id, resolve);
            send({ type: 'upload', id, name: file.name || 'image.png', data });
          });
        },
      },
    },
  });
  editor.on((listener) => {
    listener.markdownUpdated((_ctx, md, prev) => {
      if (myVersion !== version || md === prev) return;
      clearTimeout(changeTimer);
      send({ type: 'dirty' });
      changeTimer = setTimeout(() => send({ type: 'changed', markdown: md }), 400);
    });
  });
  await editor.create();
  if (myVersion !== version) { await editor.destroy(); return; }
  crepe = editor;
}

window.pm = {
  load: (markdown, url) => {
    baseUrl = url || '';
    clearTimeout(changeTimer);
    return create(markdown || '');
  },
  uploaded: (id, url) => {
    const resolve = pendingUploads.get(String(id));
    if (resolve) { pendingUploads.delete(String(id)); resolve(url); }
  },
  getMarkdown: () => (crepe ? crepe.getMarkdown() : ''),
  focus: () => document.querySelector('.ProseMirror')?.focus(),
  setTheme: (theme) => { document.documentElement.dataset.theme = theme === 'light' ? 'light' : 'dark'; },
};

document.addEventListener('keydown', (e) => {
  // Ctrl+P opens the app's command palette (and not the print dialog).
  if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'p') {
    e.preventDefault();
    send({ type: 'palette' });
    return;
  }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
    e.preventDefault();
    if (crepe) { clearTimeout(changeTimer); send({ type: 'save', markdown: crepe.getMarkdown() }); }
  }
});

// Links open in the system browser instead of navigating the editor away.
document.addEventListener('click', (e) => {
  const a = e.target.closest && e.target.closest('a[href]');
  if (a && (e.ctrlKey || e.metaKey)) {
    e.preventDefault();
    send({ type: 'openLink', href: a.getAttribute('href') });
  }
}, true);

send({ type: 'ready' });
