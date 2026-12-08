// Photo gallery enhancement (slice L4). Without this script the page shows every photo in a plain list.
// With it, one photo shows at a time with previous/next buttons, arrow keys, Home/End and swipe.

function element(tag, className, text) {
  const node = document.createElement(tag);
  node.className = className;
  if (text) node.textContent = text;
  return node;
}

export function enhance(root) {
  const items = [...root.querySelectorAll('.gallery__item')];
  if (items.length < 2) return;

  root.classList.add('gallery--enhanced');
  root.setAttribute('role', 'group');
  root.setAttribute('aria-roledescription', 'carousel');
  root.tabIndex = 0;

  const status = element('p', 'gallery__status');
  status.setAttribute('aria-live', 'polite');
  const previous = element('button', 'gallery__button gallery__button--previous', '‹');
  const next = element('button', 'gallery__button gallery__button--next', '›');
  for (const [button, label] of [[previous, 'Previous photo'], [next, 'Next photo']]) {
    button.type = 'button';
    button.setAttribute('aria-label', label);
  }

  const list = root.querySelector('.gallery__list');
  root.append(previous, next, status);

  let index = 0;
  function show(target) {
    index = (target + items.length) % items.length;
    items.forEach((item, i) => { item.hidden = i !== index; });
    status.textContent = `Photo ${index + 1} of ${items.length}`;
  }

  previous.addEventListener('click', () => show(index - 1));
  next.addEventListener('click', () => show(index + 1));
  root.addEventListener('keydown', (event) => {
    if (event.target instanceof HTMLButtonElement && (event.key === 'Enter' || event.key === ' ')) return;
    switch (event.key) {
      case 'ArrowLeft': show(index - 1); break;
      case 'ArrowRight': show(index + 1); break;
      case 'Home': show(0); break;
      case 'End': show(items.length - 1); break;
      default: return;
    }
    event.preventDefault();
  });

  let startX = null;
  list.addEventListener('pointerdown', (event) => { startX = event.clientX; });
  list.addEventListener('pointerup', (event) => {
    if (startX === null) return;
    const distance = event.clientX - startX;
    startX = null;
    if (Math.abs(distance) > 48) show(index + (distance < 0 ? 1 : -1));
  });
  list.addEventListener('pointercancel', () => { startX = null; });

  show(0);
}

document.querySelectorAll('[data-gallery]').forEach(enhance);
