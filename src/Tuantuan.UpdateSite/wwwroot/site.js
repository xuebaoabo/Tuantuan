const element = (id) => document.getElementById(id);
let latestHash = '';

async function copyText(value, button) {
  if (!value) return;
  try {
    if (navigator.clipboard && window.isSecureContext) await navigator.clipboard.writeText(value);
    else {
      const field = document.createElement('textarea');
      field.value = value;
      field.setAttribute('aria-label', '待复制内容');
      document.body.append(field);
      field.select();
      const copied = document.execCommand('copy');
      field.remove();
      if (!copied) throw new Error('copy failed');
    }
    button.textContent = '已复制';
    setTimeout(() => { button.textContent = '复制'; }, 1800);
  } catch {
    element('status').textContent = '未能自动复制，请选中校验值后手动复制。';
  }
}

function renderRelease(release, isLatest) {
  const entry = document.createElement('details');
  entry.className = 'release-entry';
  entry.open = isLatest;
  const summary = document.createElement('summary');
  const title = document.createElement('strong');
  title.textContent = `v${release.version}`;
  const date = document.createElement('time');
  date.dateTime = release.releaseDate;
  date.textContent = release.releaseDate;
  summary.append(title, date);
  if (isLatest) {
    const badge = document.createElement('span');
    badge.className = 'new-tag';
    badge.textContent = '最新';
    summary.append(badge);
  }
  const notes = document.createElement('ul');
  notes.className = 'release-notes';
  for (const line of release.notes.split(/\r?\n/).filter((line) => line.trim())) {
    const item = document.createElement('li');
    item.textContent = line.replace(/^\s*[-*]\s+/, '').replace(/^#+\s*/, '');
    notes.append(item);
  }
  const link = document.createElement('a');
  link.className = 'release-link';
  link.href = release.url;
  link.textContent = `下载 v${release.version} · ${(release.size / 1024 / 1024).toFixed(1)} MB ↗`;
  entry.append(summary, notes, link);
  return entry;
}

async function loadReleases() {
  const refresh = element('refresh');
  refresh.disabled = true;
  element('status').textContent = '';
  try {
    const response = await fetch('/api/releases', { cache: 'no-store' });
    if (!response.ok) throw new Error('request failed');
    const { releases } = await response.json();
    if (!Array.isArray(releases)) throw new Error('invalid response');
    const list = element('release-list');
    list.replaceChildren();
    if (!releases.length) {
      element('latest-version').textContent = '即将见面';
      element('latest-meta').textContent = '生成首个完整安装包后，这里会自动出现下载入口。';
      element('release-badge').textContent = '等待发布';
      element('download').removeAttribute('href');
      element('download').classList.add('disabled');
      element('download').setAttribute('aria-disabled', 'true');
      element('latest-hash').textContent = '—';
      latestHash = '';
      element('copy-hash').disabled = true;
      const empty = document.createElement('p');
      empty.className = 'empty';
      empty.textContent = '尚无可下载的正式版本。';
      list.append(empty);
      return;
    }
    const latest = releases[0];
    element('latest-version').textContent = `v${latest.version}`;
    element('latest-meta').textContent = `${latest.releaseDate} 发布 · ${(latest.size / 1024 / 1024).toFixed(1)} MB`;
    element('release-badge').textContent = '可下载';
    element('download').href = latest.url;
    element('download').classList.remove('disabled');
    element('download').removeAttribute('aria-disabled');
    latestHash = latest.sha256;
    element('latest-hash').textContent = latestHash;
    element('latest-hash').title = latestHash;
    element('copy-hash').disabled = false;
    releases.forEach((release, index) => list.append(renderRelease(release, index === 0)));
  } catch {
    element('status').textContent = '暂时无法读取版本，请确认本地更新网站仍在运行，然后点击“刷新版本”。';
    element('release-badge').textContent = '连接中断';
  } finally {
    refresh.disabled = false;
  }
}

element('copy-hash').addEventListener('click', () => copyText(latestHash, element('copy-hash')));
element('refresh').addEventListener('click', loadReleases);
loadReleases();
