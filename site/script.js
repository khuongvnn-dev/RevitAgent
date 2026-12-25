// The page also works without this file. It folds the index on a small screen, marks the section you are
// reading, adds the copy buttons and keeps your place when you change the language.

const words = document.body.dataset;

// The index: always open beside the text, closed above it on a small screen
const index = document.querySelector('.toc details');
const wide = matchMedia('(min-width: 68rem)');
const fold = () => { index.open = wide.matches; };
fold();
wide.addEventListener('change', fold);

const links = [...index.querySelectorAll('a')];
const sections = links.map(link => document.querySelector(link.hash));
const otherLanguage = document.querySelector('.lang a');

function mark() {
  const atEnd = innerHeight + scrollY >= document.documentElement.scrollHeight - 2;
  const current = atEnd ? sections.length - 1 : sections.findLastIndex(section => section.getBoundingClientRect().top < innerHeight / 3);
  links.forEach((link, i) => {
    if (i === current) link.setAttribute('aria-current', 'true');
    else link.removeAttribute('aria-current');
  });
  otherLanguage.hash = current < 0 ? '' : sections[current].id;
}
addEventListener('scroll', mark, { passive: true });
addEventListener('resize', mark);
mark();

index.addEventListener('click', event => {
  if (!wide.matches && event.target.closest('a')) index.open = false;
});

for (const text of document.querySelectorAll('.say q, .say code')) {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'copy';
  button.textContent = words.copy;
  button.addEventListener('click', async () => {
    if (!await copy(text)) return;
    button.textContent = words.copied;
    setTimeout(() => { button.textContent = words.copy; }, 2000);
  });
  text.after(button);
}

async function copy(element) {
  try {
    await navigator.clipboard.writeText(element.textContent);
    return true;
  } catch {
    // An old browser, or one that does not allow it for a file on the disk. If this fails too, the text stays selected.
    getSelection().selectAllChildren(element);
    return document.execCommand('copy');
  }
}
