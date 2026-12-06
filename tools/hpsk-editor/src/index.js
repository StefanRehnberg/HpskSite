/* Sajtens textredigerare. Byggs till EN fil, src/HpskSite/wwwroot/js/hpsk-editor.js (npm run build i tools/hpsk-editor), och används som
   window.HpskEditor. Motorn är Tiptap/ProseMirror (MIT-licens, ingen licensnyckel, inga laddningsgränser, inget som hämtas från en extern server).

   Den ersätter CKEditor 5, som kräver betald licens över 1 000 laddningar i månaden och som hade ett fel med ordförslag på Android (SwiftKey):
   ett ord som fortfarande är "composing text" fördubblades när man valde förslaget.

   Texten lagras som samma HTML som förut, så gamla nyheter och sidor öppnas oförändrade och servern (SiteHtmlSanitizer) behöver inte ändras:
     - bild:      <figure class="image [image_resized] [image-style-align-left|right|…]" style="width:50%"><img src alt></figure>
     - signatur:  <hpsk-signatur member="123"></hpsk-signatur>
     - tabell:    <table> (CKEditors <figure class="table"> läses också)
     - lista:     <li>text</li> (utan stycke inuti, som CKEditor skrev det)

   Användning:
     HpskEditor.create(element, { toolbar: ['heading','|','bold','italic','link'], data: '<p>…</p>' }).then(ed => { ed.getData(); ed.setData(html); ed.onChange(fn); ed.destroy(); });
   `element` är en div (editorn ritas i den) eller en textarea (editorn ritas efter den, textarean döljs och hålls i takt).
   Inga prompt/confirm/alert: länkdialogen är en rad under verktygsraden. */
import { Editor, Node, mergeAttributes } from '@tiptap/core';
import StarterKit from '@tiptap/starter-kit';
import { Placeholder } from '@tiptap/extensions';
import { Table, TableRow, TableHeader, TableCell } from '@tiptap/extension-table';

// ───── Bilden (samma HTML som CKEditor skrev) ─────
const ALIGN_CLASS = { left: 'image-style-align-left', right: 'image-style-align-right', 'block-left': 'image-style-block-align-left', 'block-right': 'image-style-block-align-right' };
const WIDTH_RX = /width\s*:\s*(\d{1,3}(?:\.\d+)?)\s*%/;

function alignOf(el) {
  const c = el.classList;
  if (c.contains('image-style-align-left')) return 'left';
  if (c.contains('image-style-align-right') || c.contains('image-style-side')) return 'right';
  if (c.contains('image-style-block-align-left')) return 'block-left';
  if (c.contains('image-style-block-align-right')) return 'block-right';
  return null;
}

const ImageBlock = Node.create({
  name: 'imageBlock',
  group: 'block',
  atom: true,
  selectable: true,
  draggable: true,
  addAttributes() {
    return { src: { default: null }, alt: { default: '' }, width: { default: null }, align: { default: null } };
  },
  parseHTML() {
    return [
      {
        tag: 'figure', priority: 60,
        getAttrs: el => {
          if (!el.classList.contains('image')) return false;
          const img = el.querySelector('img');
          if (!img || !img.getAttribute('src')) return false;
          const w = WIDTH_RX.exec(el.getAttribute('style') || '');
          return { src: img.getAttribute('src'), alt: img.getAttribute('alt') || '', width: w ? w[1] + '%' : null, align: alignOf(el) };
        },
        contentElement: () => document.createElement('span'),
      },
      { tag: 'img[src]', priority: 40, getAttrs: el => ({ src: el.getAttribute('src'), alt: el.getAttribute('alt') || '' }) },
    ];
  },
  renderHTML({ node }) {
    const { src, alt, width, align } = node.attrs;
    const cls = ['image'];
    if (width) cls.push('image_resized');
    if (align && ALIGN_CLASS[align]) cls.push(ALIGN_CLASS[align]);
    const attrs = { class: cls.join(' ') };
    if (width) attrs.style = 'width:' + width + ';';
    return ['figure', attrs, ['img', { src, alt: alt || '' }]];
  },
});

// ───── Signaturen: bara ett medlemsnummer, ritas som en ruta (avatar, namn, roll) som går att markera men inte skriva i ─────
const Signature = Node.create({
  name: 'siteSignature',
  group: 'block',
  atom: true,
  selectable: true,
  draggable: true,
  addOptions() { return { render: null }; },
  addAttributes() { return { memberId: { default: null } }; },
  parseHTML() {
    return [{ tag: 'hpsk-signatur', getAttrs: el => { const id = parseInt(el.getAttribute('member'), 10); return id > 0 ? { memberId: id } : false; } }];
  },
  renderHTML({ node }) { return ['hpsk-signatur', { member: String(node.attrs.memberId) }]; },
  addNodeView() {
    const render = this.options.render;
    return ({ node }) => {
      const dom = document.createElement('div');
      dom.className = 'hs-sig-edit';
      dom.setAttribute('data-sig-member', String(node.attrs.memberId));
      dom.contentEditable = 'false';
      const body = document.createElement('div');
      body.className = 'hs-sig-edit-body';
      dom.append(body);
      if (render) render(body, node.attrs.memberId);
      return { dom, ignoreMutation: () => true };
    };
  },
});

// ───── Rensning av den HTML Tiptap skriver, så att den blir som CKEditors (och som den publika CSS:en är gjord för) ─────
function cleanHtml(html) {
  const t = document.createElement('template');
  t.innerHTML = html;
  t.content.querySelectorAll('colgroup').forEach(x => x.remove());
  t.content.querySelectorAll('table').forEach(x => x.removeAttribute('style'));
  t.content.querySelectorAll('li, td, th').forEach(cell => {
    const kids = [...cell.children];
    if (kids.length === 1 && kids[0].tagName === 'P' && !kids[0].attributes.length && cell.childNodes.length === 1) {
      const p = kids[0];
      while (p.firstChild) cell.insertBefore(p.firstChild, p);
      p.remove();
    }
  });
  return t.innerHTML;
}

const el = (tag, attrs, ...kids) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === null || v === undefined || v === false) continue;
    if (k === 'class') e.className = v; else e.setAttribute(k, v === true ? '' : v);
  }
  for (const k of kids.flat()) if (k !== null && k !== undefined && k !== false) e.append(k.nodeType ? k : document.createTextNode(k));
  return e;
};

const SAFE_LINK_RX = /^(https:|mailto:|tel:|\/(?!\/)|#)/i;
/** Gör en inskriven adress till en länk servern släpper igenom (https, mailto, tel, egen relativ adress), eller null. */
function normalizeUrl(raw) {
  let u = String(raw || '').trim();
  if (!u || /\s/.test(u)) return null;
  if (/^http:\/\//i.test(u)) u = 'https://' + u.slice(7);
  if (!/^[a-z][a-z0-9+.-]*:/i.test(u) && !/^[/#]/.test(u)) u = (u.includes('@') && !u.includes('/')) ? 'mailto:' + u : 'https://' + u;
  return SAFE_LINK_RX.test(u) && !u.startsWith('//') ? u : null;
}

const HEADING_LABEL = { 2: 'Rubrik', 3: 'Underrubrik', 4: 'Understa rubrik' };
const BUTTONS = {
  bold: { icon: 'bi-type-bold', label: 'Fet', active: e => e.isActive('bold'), run: e => e.chain().focus().toggleBold().run() },
  italic: { icon: 'bi-type-italic', label: 'Kursiv', active: e => e.isActive('italic'), run: e => e.chain().focus().toggleItalic().run() },
  underline: { icon: 'bi-type-underline', label: 'Understruken', active: e => e.isActive('underline'), run: e => e.chain().focus().toggleUnderline().run() },
  strikethrough: { icon: 'bi-type-strikethrough', label: 'Genomstruken', active: e => e.isActive('strike'), run: e => e.chain().focus().toggleStrike().run() },
  codeBlock: { icon: 'bi-code-square', label: 'Kodblock', active: e => e.isActive('codeBlock'), run: e => e.chain().focus().toggleCodeBlock().run() },
  bulletedList: { icon: 'bi-list-ul', label: 'Punktlista', active: e => e.isActive('bulletList'), run: e => e.chain().focus().toggleBulletList().run() },
  numberedList: { icon: 'bi-list-ol', label: 'Numrerad lista', active: e => e.isActive('orderedList'), run: e => e.chain().focus().toggleOrderedList().run() },
  blockQuote: { icon: 'bi-quote', label: 'Citat', active: e => e.isActive('blockquote'), run: e => e.chain().focus().toggleBlockquote().run() },
  insertTable: { icon: 'bi-table', label: 'Infoga tabell', active: () => false, run: e => e.chain().focus().insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run(), disabledIf: e => e.isActive('table') },
  undo: { icon: 'bi-arrow-counterclockwise', label: 'Ångra', active: () => false, run: e => e.chain().focus().undo().run(), disabledIf: e => !e.can().undo() },
  redo: { icon: 'bi-arrow-clockwise', label: 'Gör om', active: () => false, run: e => e.chain().focus().redo().run(), disabledIf: e => !e.can().redo() },
};
const TABLE_BUTTONS = [
  ['Rad ovanför', 'addRowBefore'], ['Rad under', 'addRowAfter'], ['Ta bort rad', 'deleteRow'],
  ['Kolumn till vänster', 'addColumnBefore'], ['Kolumn till höger', 'addColumnAfter'], ['Ta bort kolumn', 'deleteColumn'], ['Ta bort tabellen', 'deleteTable'],
];

/**
 * Skapar en redigerare i `host` (div eller textarea). Svarar med ett objekt:
 *   getData() / setData(html) / onChange(fn) / focus() / destroy() / updateSource()
 *   insertImage({ src, alt }) · selectedImage() · setImageWidth('50%' | null) · setImageAlign('left'|'right'|null)
 *   insertSignature(memberId) · tiptap (den råa motorn)
 * Alternativ: toolbar, data, label, headings [2,3], placeholder, minHeight (px), signature { render(el, id) }, uploadImage(file) → { url, alt }.
 */
function create(host, opts) {
  opts = opts || {};
  return new Promise((resolve, reject) => {
    try { resolve(build(host, opts)); } catch (e) { reject(e); }
  });
}

function build(host, opts) {
  const isTextarea = host.tagName === 'TEXTAREA';
  const initial = opts.data !== undefined && opts.data !== null ? opts.data : (isTextarea ? host.value : host.innerHTML);
  const levels = opts.headings && opts.headings.length ? opts.headings : [2, 3];
  const items = opts.toolbar || ['heading', '|', 'bold', 'italic', 'link', 'bulletedList', 'numberedList', 'blockQuote', 'insertTable', '|', 'undo', 'redo'];

  const wrap = el('div', { class: 'hpsk-ed' });
  const toolbar = el('div', { class: 'hpsk-ed-toolbar', role: 'toolbar', 'aria-label': 'Textformatering' });
  const linkRow = el('div', { class: 'hpsk-ed-linkrow d-none' });
  const tableRow = el('div', { class: 'hpsk-ed-tablerow d-none', role: 'toolbar', 'aria-label': 'Tabell' });
  const imageRow = el('div', { class: 'hpsk-ed-imagerow d-none', role: 'toolbar', 'aria-label': 'Bild' });
  const surface = el('div', { class: 'hpsk-ed-surface' });
  if (opts.minHeight) surface.style.minHeight = opts.minHeight + 'px';
  wrap.append(toolbar, linkRow, tableRow, imageRow, surface);
  if (isTextarea) { host.style.display = 'none'; host.after(wrap); } else { host.textContent = ''; host.append(wrap); }

  const extensions = [
    StarterKit.configure({
      heading: { levels },
      // Genomstruken text och kodblock finns bara i de textrutor som har knapparna för dem (servern släpper igenom s, code och pre).
      code: false, horizontalRule: false, strike: items.includes('strikethrough') ? {} : false, codeBlock: items.includes('codeBlock') ? {} : false,
      link: { openOnClick: false, autolink: false, linkOnPaste: false, HTMLAttributes: { target: null, rel: null }, isAllowedUri: u => SAFE_LINK_RX.test(String(u)) && !String(u).startsWith('//') },
    }),
    Table.configure({ resizable: false }), TableRow, TableHeader, TableCell,
    ImageBlock,
  ];
  if (opts.signature) extensions.push(Signature.configure({ render: opts.signature.render }));
  if (opts.placeholder) extensions.push(Placeholder.configure({ placeholder: opts.placeholder }));

  const listeners = [];
  const editor = new Editor({
    element: surface,
    extensions,
    content: initial,
    editorProps: {
      attributes: { class: 'hpsk-ed-content', role: 'textbox', 'aria-multiline': 'true', 'aria-label': opts.label || 'Text', lang: 'sv', spellcheck: 'true' },
      handlePaste: (view, ev) => {
        const f = ev.clipboardData && [...ev.clipboardData.files].find(x => /^image\//.test(x.type));
        if (f && opts.uploadImage) { ev.preventDefault(); addUpload(f); return true; }
        return false;
      },
      handleDrop: (view, ev) => {
        const f = ev.dataTransfer && [...ev.dataTransfer.files].find(x => /^image\//.test(x.type));
        if (f && opts.uploadImage) { ev.preventDefault(); addUpload(f); return true; }
        return false;
      },
    },
    onUpdate: () => { sync(); listeners.forEach(fn => fn()); },
    onTransaction: () => refresh(),
  });

  function getData() { return editor.isEmpty ? '' : cleanHtml(editor.getHTML()); }
  function sync() { if (isTextarea) host.value = getData(); }

  async function addUpload(file) {
    if (!opts.uploadImage) return;
    try {
      const r = await opts.uploadImage(file);
      if (r && r.url) api.insertImage({ src: r.url, alt: r.alt || '' });
    } catch (e) { console.error('Bilden kunde inte laddas upp:', e && (e.message || e)); }
  }

  // ───── Verktygsraden ─────
  const refreshers = [];
  function button(icon, label, onClick) {
    const b = el('button', { type: 'button', class: 'hpsk-ed-btn', title: label, 'aria-label': label, 'aria-pressed': 'false' }, el('i', { class: 'bi ' + icon, 'aria-hidden': 'true' }));
    b.addEventListener('mousedown', ev => ev.preventDefault());   // behåll markeringen i texten
    b.addEventListener('click', ev => { ev.preventDefault(); onClick(); });
    return b;
  }

  for (const it of items) {
    if (it === '|') { toolbar.append(el('span', { class: 'hpsk-ed-sep', 'aria-hidden': 'true' })); continue; }
    if (it === 'heading') {
      const sel = el('select', { class: 'hpsk-ed-select', 'aria-label': 'Typ av stycke' },
        el('option', { value: 'p' }, 'Vanlig text'), levels.map(l => el('option', { value: String(l) }, HEADING_LABEL[l] || ('Rubrik ' + l))));
      sel.addEventListener('change', () => {
        const v = sel.value, c = editor.chain().focus();
        if (v === 'p') c.setParagraph().run(); else c.setHeading({ level: parseInt(v, 10) }).run();
      });
      toolbar.append(sel);
      refreshers.push(() => { const lv = levels.find(l => editor.isActive('heading', { level: l })); sel.value = lv ? String(lv) : 'p'; });
      continue;
    }
    if (it === 'link') {
      const b = button('bi-link-45deg', 'Länk', () => toggleLinkRow());
      toolbar.append(b);
      refreshers.push(() => { const on = editor.isActive('link'); b.classList.toggle('active', on); b.setAttribute('aria-pressed', on ? 'true' : 'false'); });
      continue;
    }
    if (it === 'uploadImage' && opts.uploadImage) {
      const inp = el('input', { type: 'file', accept: 'image/jpeg,image/png,image/gif,image/webp', class: 'd-none', 'aria-label': 'Välj en bild att ladda upp' });
      inp.addEventListener('change', () => { const f = inp.files[0]; inp.value = ''; if (f) addUpload(f); });
      toolbar.append(button('bi-image', 'Infoga bild', () => inp.click()), inp);
      continue;
    }
    const def = BUTTONS[it];
    if (!def) continue;   // en knapp som inte finns hoppas över
    const b = button(def.icon, def.label, () => def.run(editor));
    toolbar.append(b);
    refreshers.push(() => {
      const on = def.active(editor);
      b.classList.toggle('active', on); b.setAttribute('aria-pressed', on ? 'true' : 'false');
      b.disabled = !!(def.disabledIf && def.disabledIf(editor));
    });
  }

  // Tabellens knappar visas bara när markören står i en tabell.
  for (const [label, cmd] of TABLE_BUTTONS) {
    const b = el('button', { type: 'button', class: 'hpsk-ed-btn hpsk-ed-btn-text' + (cmd.startsWith('delete') ? ' danger' : '') }, label);
    b.addEventListener('mousedown', ev => ev.preventDefault());
    b.addEventListener('click', ev => { ev.preventDefault(); editor.chain().focus()[cmd]().run(); });
    tableRow.append(b);
  }

  // Länkraden: en rad under verktygsraden, aldrig en dialog.
  const urlInp = el('input', { type: 'text', class: 'form-control form-control-sm', placeholder: 'Adress, till exempel https://pistol.nu', 'aria-label': 'Länkens adress', inputmode: 'url', autocapitalize: 'none', autocomplete: 'off' });
  const linkMsg = el('span', { class: 'small', role: 'status' });
  const okBtn = el('button', { type: 'button', class: 'btn btn-sm btn-primary' }, 'Använd');
  const rmBtn = el('button', { type: 'button', class: 'btn btn-sm btn-outline-secondary' }, 'Ta bort länken');
  const cancelBtn = el('button', { type: 'button', class: 'btn btn-sm btn-link' }, 'Avbryt');
  linkRow.append(urlInp, okBtn, rmBtn, cancelBtn, linkMsg);
  function closeLinkRow() { linkRow.classList.add('d-none'); linkMsg.textContent = ''; editor.chain().focus().run(); }
  function toggleLinkRow() {
    if (!linkRow.classList.contains('d-none')) { closeLinkRow(); return; }
    const has = editor.isActive('link');
    if (editor.state.selection.empty && !has) { linkRow.classList.remove('d-none'); urlInp.value = ''; linkMsg.className = 'small text-danger'; linkMsg.textContent = 'Markera först den text som ska bli en länk.'; urlInp.disabled = true; okBtn.disabled = true; return; }
    urlInp.disabled = false; okBtn.disabled = false; linkMsg.textContent = '';
    urlInp.value = has ? (editor.getAttributes('link').href || '') : '';
    rmBtn.classList.toggle('d-none', !has);
    linkRow.classList.remove('d-none');
    urlInp.focus();
  }
  function applyLink() {
    const url = normalizeUrl(urlInp.value);
    if (!url) { linkMsg.className = 'small text-danger'; linkMsg.textContent = 'Adressen går inte att använda. Skriv till exempel https://pistol.nu eller en e-postadress.'; return; }
    editor.chain().focus().extendMarkRange('link').setLink({ href: url }).run();
    closeLinkRow();
  }
  okBtn.addEventListener('click', applyLink);
  rmBtn.addEventListener('click', () => { editor.chain().focus().extendMarkRange('link').unsetLink().run(); closeLinkRow(); });
  cancelBtn.addEventListener('click', closeLinkRow);
  urlInp.addEventListener('keydown', ev => { if (ev.key === 'Enter') { ev.preventDefault(); applyLink(); } else if (ev.key === 'Escape') { ev.preventDefault(); closeLinkRow(); } });
  [okBtn, rmBtn, cancelBtn].forEach(b => b.addEventListener('mousedown', ev => ev.preventDefault()));

  // Bildens knappar visas när en bild är markerad: placering (vänster med text runt, mitten, höger med text runt) och beskrivningen (alt-texten).
  const selImage = () => { const n = editor.state.selection.node; return n && n.type.name === 'imageBlock' ? n : null; };
  const alignBtns = [['Vänster, text runt', 'left'], ['Mitten', null], ['Höger, text runt', 'right']].map(([label, value]) => {
    const b = el('button', { type: 'button', class: 'hpsk-ed-btn hpsk-ed-btn-text', 'data-img-align': value || 'center', 'aria-pressed': 'false' }, label);
    b.addEventListener('mousedown', ev => ev.preventDefault());
    b.addEventListener('click', ev => { ev.preventDefault(); editor.chain().focus().updateAttributes('imageBlock', { align: value }).run(); });
    b.hpskValue = value;
    return b;
  });
  const altInp = el('input', { type: 'text', class: 'form-control form-control-sm', maxlength: '200', placeholder: 'Beskriv bilden för den som inte ser den', 'aria-label': 'Beskrivning av bilden' });
  const decoId = 'hpskEdDeco' + Math.random().toString(36).slice(2, 8);
  const decoInp = el('input', { type: 'checkbox', class: 'form-check-input', id: decoId });
  const altSave = el('button', { type: 'button', class: 'btn btn-sm btn-outline-primary' }, 'Spara beskrivningen');
  const altMsg = el('span', { class: 'small', role: 'status' });
  decoInp.addEventListener('change', () => { altInp.disabled = decoInp.checked; });
  function saveAlt() {
    const text = altInp.value.trim();
    if (!decoInp.checked && !text) { altMsg.className = 'small text-danger'; altMsg.textContent = 'Beskriv bilden, eller välj att den bara är dekoration.'; return; }
    editor.chain().focus().updateAttributes('imageBlock', { alt: decoInp.checked ? '' : text }).run();
    altMsg.className = 'small text-success'; altMsg.textContent = 'Sparat.';
  }
  altSave.addEventListener('click', saveAlt);
  altInp.addEventListener('keydown', ev => { if (ev.key === 'Enter') { ev.preventDefault(); saveAlt(); } });
  imageRow.append(el('span', { class: 'small text-muted' }, 'Bilden:'), ...alignBtns, altInp,
    el('span', { class: 'form-check mb-0' }, decoInp, el('label', { class: 'form-check-label small', for: decoId }, 'Bara dekoration')), altSave, altMsg);
  let lastImagePos = -1;

  function refresh() {
    refreshers.forEach(fn => fn());
    tableRow.classList.toggle('d-none', !editor.isActive('table'));
    const img = selImage();
    imageRow.classList.toggle('d-none', !img);
    if (img) {
      alignBtns.forEach(b => { const on = (img.attrs.align || null) === b.hpskValue; b.classList.toggle('active', on); b.setAttribute('aria-pressed', on ? 'true' : 'false'); });
      const pos = editor.state.selection.from;
      if (pos !== lastImagePos) {   // fyll beskrivningsfältet bara när en ny bild markeras, inte medan man skriver
        lastImagePos = pos; altMsg.textContent = '';
        decoInp.checked = !img.attrs.alt; altInp.disabled = decoInp.checked; altInp.value = img.attrs.alt || '';
      }
    } else lastImagePos = -1;
  }
  refresh();

  const api = {
    tiptap: editor,
    getData,
    setData(html) { editor.chain().setMeta('addToHistory', false).setContent(html || '', { emitUpdate: false }).run(); sync(); },
    onChange(fn) { listeners.push(fn); },
    focus() { editor.commands.focus(); },
    updateSource() { sync(); },
    // Svarar med ett löfte (som CKEditors destroy), så att anropare som väntar på det eller fångar fel fungerar oförändrade.
    destroy() { sync(); editor.destroy(); wrap.remove(); if (isTextarea) host.style.display = ''; return Promise.resolve(); },
    insertImage({ src, alt }) { editor.chain().focus().insertContent({ type: 'imageBlock', attrs: { src, alt: alt || '' } }).run(); },
    /** Den markerade bilden som { width, align }, eller null när ingen bild är markerad. */
    selectedImage() { const n = editor.state.selection.node; return n && n.type.name === 'imageBlock' ? { width: n.attrs.width, align: n.attrs.align } : null; },
    setImageWidth(width) { return editor.chain().focus().updateAttributes('imageBlock', { width: width || null }).run(); },
    setImageAlign(align) { return editor.chain().focus().updateAttributes('imageBlock', { align: align || null }).run(); },
    insertSignature(memberId) { editor.chain().focus().insertContent({ type: 'siteSignature', attrs: { memberId } }).run(); },
    /** Själva redigeringsytan (DOM-elementet som man skriver i). */
    get editable() { return editor.view.dom; },
  };
  sync();
  editor.view.dom.hpskEditor = api;   // nås ur sidan (felsökning och webbläsarsviter): document.querySelector('.hpsk-ed-content').hpskEditor
  return api;
}

window.HpskEditor = { create, normalizeUrl, cleanHtml };
