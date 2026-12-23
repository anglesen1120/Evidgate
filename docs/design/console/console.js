/* Operator console prototype behaviour: URL-selected state/theme/language, the console shell,
   the states every screen shares, dialogs and write-only secret fields. No network, no storage. */
(function () {
  'use strict';

  const cfg = window.CONSOLE || {};
  const body = document.body;
  const params = new URLSearchParams(location.search);
  const states = body.dataset.states.split(' ');
  const state = states.includes(params.get('state')) ? params.get('state') : 'default';
  const lang = params.get('lang') === 'vi' ? 'vi' : 'en';
  const theme = ['light', 'dark'].includes(params.get('theme')) ? params.get('theme') : '';
  /* These states are a modal over the default screen, not a screen of their own. */
  const dialogState = !!document.getElementById('dlg-' + state) || state === 'reauth' || state === 'reauth-command';
  const content = dialogState ? (cfg.dialogBase || {})[state] || 'default' : state;
  const hideOn = (body.dataset.hide || 'loading error refused expired').split(' ');
  /* Every screen reached after a 412 shows the revision that someone else published. */
  const NEWER = ['stale', 'stale-current', 'stale-kept', 'stale-published'];
  /* A later outcome reached from a stale screen keeps showing that newer revision. */
  const afterStale = params.get('after') === 'stale';
  const newer = afterStale || NEWER.includes(content);
  const tokens = newer ? [content, 'newer'] : [content];
  /* A page's `after` map names what one outcome hands to the next, e.g. a just-published revision. */
  if (Object.values(cfg.after || {}).includes(params.get('after'))) tokens.push(params.get('after'));

  const esc = (text) => String(text).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/"/g, '&quot;');
  const L = (en, vi) => `<span data-vi="${esc(vi)}">${esc(en)}</span>`;

  const STATE_LABELS = {
    default: ['Default', 'Mặc định'],
    loading: ['Loading', 'Đang tải'],
    empty: ['Empty', 'Trống'],
    error: ['Error', 'Lỗi'],
    success: ['Success', 'Thành công'],
    'success-cap': ['Spend cap saved', 'Đã lưu hạn mức chi'],
    'success-entra': ['Entra ID published', 'Đã công bố Entra ID'],
    'success-other': ['Default or mail published', 'Đã công bố mặc định hoặc thư'],
    copied: ['Earlier values copied', 'Đã chép giá trị cũ'],
    'new-plan': ['New plan draft', 'Bản nháp gói mới'],
    'published-new': ['New plan published', 'Đã công bố gói mới'],
    'published-starter': ['Starter revision published', 'Đã công bố bản sửa đổi starter'],
    'no-grant': ['No support grant', 'Chưa có quyền hỗ trợ'],
    'granted-read': ['Grant without usage or deletion', 'Quyền không gồm mức dùng và xoá'],
    invalid: ['Invalid input', 'Dữ liệu không hợp lệ'],
    stale: ['Stale revision', 'Bản sửa đổi đã cũ'],
    'stale-current': ['Stale: current values used', 'Bản cũ: đã dùng giá trị hiện tại'],
    'stale-kept': ['Stale: my values kept', 'Bản cũ: giữ giá trị của tôi'],
    'stale-published': ['Published after a stale revision', 'Đã công bố sau bản sửa đổi cũ'],
    shadow: ['AI in shadow mode', 'AI ở chế độ shadow'],
    refused: ['Refused', 'Bị từ chối'],
    expired: ['Session expired', 'Phiên đã hết hạn'],
    expiring: ['Session about to expire', 'Phiên sắp hết hạn'],
    reauth: ['Recent sign-in needed (secret)', 'Cần đăng nhập lại (khoá bí mật)'],
    'reauth-command': ['Recent sign-in needed (command, proposed)', 'Cần đăng nhập lại (lệnh, đề xuất)'],
    revision: ['Revision details', 'Chi tiết bản sửa đổi'],
    stopped: ['AI stopped', 'AI đã dừng'],
    'confirm-disable': ['Confirm stop AI', 'Xác nhận dừng AI'],
    'confirm-restore': ['Confirm restore AI', 'Xác nhận khôi phục AI'],
    'test-queued': ['Test send queued', 'Thư thử đang chờ'],
    'test-accepted': ['Test send accepted', 'Thư thử đã được nhận'],
    'test-failed': ['Test send failed', 'Thư thử thất bại'],
    assigned: ['Plan assigned', 'Đã gán gói'],
    exhausted: ['Allowance exhausted', 'Đã hết hạn mức'],
    approval: ['Waiting for second approver', 'Chờ người duyệt thứ hai'],
    'confirm-assign': ['Confirm assignment', 'Xác nhận gán gói'],
    pending: ['Grant requested', 'Đã gửi yêu cầu cấp quyền'],
    granted: ['Grant approved', 'Quyền hỗ trợ đã được duyệt'],
    'grant-expired': ['Grant expired', 'Quyền hỗ trợ đã hết hạn'],
    'confirm-delete': ['Confirm deletion', 'Xác nhận xoá tổ chức'],
    'delete-queued': ['Deletion queued', 'Xoá đang chờ'],
    'delete-running': ['Deletion running', 'Đang xoá'],
    'delete-done': ['Deletion done', 'Đã xoá xong'],
    'delete-failed': ['Deletion failed', 'Xoá thất bại'],
    closed: ['Sign-in closed', 'Đăng nhập đang đóng'],
    attempt: ['Attempt not verified', 'Không xác minh được lượt đăng nhập'],
    unavailable: ['Provider unavailable', 'Nhà cung cấp không sẵn sàng'],
    throttled: ['Too many attempts', 'Quá nhiều lần thử'],
    'signed-out': ['Signed out', 'Đã đăng xuất'],
  };

  const NAV = [
    ['settings', '02-settings.html', 'Settings and history', 'Cấu hình và lịch sử', 'G1'],
    ['ai', '03-ai-settings.html', 'AI settings', 'Cấu hình AI', 'G1'],
    ['customer', '04-customer-sign-in.html', 'Customer sign-in and mail', 'Đăng nhập khách hàng và thư', 'G1'],
    ['plans', '05-plans.html', 'Plans and quotas', 'Gói và hạn mức', 'G2'],
    ['tenants', '06-tenants.html', 'Tenants and support', 'Tổ chức và hỗ trợ', 'G2'],
    ['runner', '07-hosted-runner.html', 'Hosted runner', 'Runner được lưu trữ', 'G2'],
  ];

  function url(page, next) {
    const q = new URLSearchParams();
    if (next && next !== 'default') q.set('state', next);
    if (theme) q.set('theme', theme);
    if (lang !== 'en') q.set('lang', lang);
    const query = q.toString();
    return page + (query ? '?' + query : '');
  }
  const here = location.pathname.split('/').pop() || 'index.html';
  const go = (next) => location.assign(url(here, next));

  /* A typed secret never survives an outcome or a navigation. */
  function discardSecrets() {
    document.querySelectorAll('input[data-secret-input]').forEach((input) => (input.value = ''));
  }

  function navLinks() {
    return NAV.map(([key, page, en, vi, phase]) => {
      const current = key === body.dataset.nav;
      const mark = phase === 'G2' ? `<span class="v3-badge v3-badge--info">G2</span>` : '';
      return `<a class="v3-nav__item${current ? ' v3-active' : ''}"${current ? ' aria-current="page"' : ''} href="${url(page)}">${L(en, vi)}${mark}</a>`;
    }).join('');
  }

  function brand() {
    return `<div class="c-brand">Evidgate<small>${L('Operator console', 'Bảng điều khiển vận hành')}</small></div>`;
  }

  function buildShell(main) {
    const signedOut = state === 'expired';
    const grant = (cfg.grantStates || []).includes(content);
    const session = signedOut
      ? `<span>${L('Not signed in', 'Chưa đăng nhập')}</span>`
      : `<span>${L('Operator', 'Người vận hành')} <code>00000000-0000-4000-8000-00000000a001</code></span>
         <span>${L('Idle timeout 14:30 UTC · session ends 21:00 UTC', 'Hết hạn khi không hoạt động lúc 14:30 UTC · phiên kết thúc lúc 21:00 UTC')}</span>
         ${grant ? `<span class="v3-badge v3-warning">${L('Support access: organization …00a1 until 18:00 UTC', 'Quyền hỗ trợ: tổ chức …00a1 đến 18:00 UTC')}</span>` : ''}`;
    const shell = document.createElement('div');
    shell.className = 'c-shell';
    shell.innerHTML = `
      <nav class="c-side" aria-label="Console" data-label-vi="Bảng điều khiển">${brand()}${signedOut ? '' : `<div class="c-nav">${navLinks()}</div>`}</nav>
      <div class="c-col">
        <header class="v3-topbar c-top">
          <div class="c-brand-top">${brand()}</div>
          ${signedOut ? '' : `<details class="c-menu"><summary>${L('Menu', 'Trình đơn')}</summary><nav class="c-nav" aria-label="Console" data-label-vi="Bảng điều khiển">${navLinks()}</nav></details>`}
          <div class="c-session">${session}</div>
          <div class="v3-topbar__tools">
            <button type="button" class="v3-btn v3-btn--ghost" data-toggle-lang lang="${lang === 'vi' ? 'en' : 'vi'}">${lang === 'vi' ? 'English' : 'Tiếng Việt'}</button>
            <button type="button" class="v3-btn v3-btn--ghost" data-toggle-theme>${L('Theme', 'Giao diện sáng/tối')}</button>
            ${signedOut ? '' : `<a class="v3-btn" href="${url('01-sign-in.html', 'signed-out')}">${L('Sign out', 'Đăng xuất')}</a>`}
          </div>
        </header>
      </div>`;
    body.insertBefore(shell, main);
    shell.querySelector('.c-col').appendChild(main);
  }

  function sharedStates(main) {
    if (body.dataset.shared === 'off') return;
    const panel = document.createElement('div');
    panel.className = 'c-stack c-shared';
    const requestId = `<p class="c-hint">${L('Request id', 'Mã yêu cầu')} <code>req-example-0007</code></p>`;
    let html = '';
    if (state === 'loading') {
      html = `<div class="v3-panel c-state" role="status">
        <p>${L('Loading…', 'Đang tải…')}</p>
        <div class="v3-skeleton" aria-hidden="true"><i></i><i></i></div>
        <div class="v3-skeleton" aria-hidden="true"><i></i><i></i></div></div>`;
    } else if (state === 'error') {
      html = `<div class="c-banner c-banner--danger" role="alert">
        <h2 tabindex="-1" data-focus>${L('This screen could not be loaded', 'Không tải được màn hình này')}</h2>
        <p>${L('The operator service is not available right now. Nothing was changed. Try again shortly.', 'Dịch vụ vận hành hiện không sẵn sàng. Không có gì bị thay đổi. Hãy thử lại sau ít phút.')}</p>
        ${requestId}<button type="button" class="v3-btn" data-go="default">${L('Try again', 'Thử lại')}</button></div>`;
    } else if (state === 'refused' && hideOn.includes('refused')) {
      html = `<div class="c-banner c-banner--danger" role="alert">
        <h2 tabindex="-1" data-focus>${L('The server refused this request', 'Máy chủ từ chối yêu cầu này')}</h2>
        <p>${L('You are signed in, but this operator account may not open or change this screen. Nothing was changed.', 'Bạn đã đăng nhập, nhưng tài khoản vận hành này không được mở hoặc thay đổi màn hình này. Không có gì bị thay đổi.')}</p>
        ${requestId}<a class="v3-btn" href="${url('02-settings.html')}">${L('Back to settings', 'Quay lại cấu hình')}</a></div>`;
    } else if (state === 'expired') {
      html = `<div class="c-banner c-banner--warning" role="alert">
        <h2 tabindex="-1" data-focus>${L('Your session ended', 'Phiên của bạn đã kết thúc')}</h2>
        <p>${L('Anything you typed was discarded, including secrets, and nothing more was saved. Sign in again to continue.', 'Mọi nội dung bạn đã nhập đều bị huỷ, kể cả khoá bí mật, và không có gì được lưu thêm. Hãy đăng nhập lại để tiếp tục.')}</p>
        <a class="v3-btn v3-btn--primary" href="${url('01-sign-in.html')}">${L('Sign in again', 'Đăng nhập lại')}</a></div>`;
    } else if (state === 'stale' && cfg.stale) {
      const rows = cfg.stale.rows
        .map(
          ([, en, vi, yours, current]) => `<tr><th scope="row">${L(en, vi)}</th>
          <td data-th="${lang === 'vi' ? 'Bạn đã nhập (chưa lưu)' : 'Yours (not saved)'}">${yours}</td>
          <td data-th="${lang === 'vi' ? 'Hiện tại trên máy chủ' : 'Current on the server'}">${current}</td></tr>`,
        )
        .join('');
      const secretNote = cfg.stale.secret
        ? `<p>${L('The secret you typed was discarded. Type it again if you still want to change it.', 'Khoá bí mật bạn đã nhập đã bị huỷ. Hãy nhập lại nếu bạn vẫn muốn thay đổi.')}</p>`
        : '';
      html = `<section class="c-banner c-banner--warning" role="alert" aria-labelledby="stale-title">
        <h2 id="stale-title" tabindex="-1" data-focus>${L('Someone else published a newer revision', 'Người khác đã công bố bản sửa đổi mới hơn')}</h2>
        <p>${L('Your change was not saved. The values below were read again from the server.', 'Thay đổi của bạn chưa được lưu. Các giá trị dưới đây được đọc lại từ máy chủ.')}</p>
        <p class="c-hint">${L('Revision on the server now', 'Bản sửa đổi hiện có trên máy chủ')} <code>${cfg.stale.revision}</code></p>
        <table class="c-compare"><caption class="v3-sr-only" data-vi="So sánh giá trị chưa lưu của bạn với giá trị hiện tại">Your unsaved values compared with the current values</caption>
          <thead><tr><th scope="col">${L('Field', 'Trường')}</th><th scope="col">${L('Yours (not saved)', 'Bạn đã nhập (chưa lưu)')}</th><th scope="col">${L('Current on the server', 'Hiện tại trên máy chủ')}</th></tr></thead>
          <tbody>${rows}</tbody></table>
        ${secretNote}
        <div class="c-actions">
          <button type="button" class="v3-btn" data-go="stale-current">${L('Use the current values', 'Dùng giá trị hiện tại')}</button>
          <button type="button" class="v3-btn" data-go="stale-kept">${L('Keep my values and review', 'Giữ giá trị của tôi để xem lại')}</button>
        </div>
        <p class="c-hint">${L('Nothing is sent until you publish again.', 'Không có gì được gửi cho đến khi bạn công bố lại.')}</p></section>`;
    } else if (state === 'stale-current') {
      html = `<div class="c-banner c-banner--info" role="status">
        <h2 tabindex="-1" data-focus>${L('The form shows the current values', 'Biểu mẫu đang hiện giá trị hiện tại')}</h2>
        <p>${L('Your unsaved values were dropped and nothing was sent. Change a value to publish again.', 'Giá trị chưa lưu của bạn đã bị bỏ và không có gì được gửi. Hãy đổi một giá trị để công bố lại.')}</p></div>`;
    } else if (state === 'stale-kept') {
      html = `<div class="c-banner c-banner--info" role="status">
        <h2 tabindex="-1" data-focus>${L('Your values are still in the form', 'Giá trị của bạn vẫn còn trong biểu mẫu')}</h2>
        <p>${L('They are not saved. Publishing creates a new revision on top of the one now on the server.', 'Chúng chưa được lưu. Công bố sẽ tạo bản sửa đổi mới tiếp theo bản hiện có trên máy chủ.')}</p></div>`;
    }
    if (!html) return;
    panel.innerHTML = html;
    const head = main.querySelector('.c-head');
    main.insertBefore(panel, head ? head.nextElementSibling : main.firstChild);
  }

  /* The server enforces the 15-minute window on secret writes only; for a command it is a proposal. */
  function reauthDialog(name) {
    const dialog = document.createElement('dialog');
    dialog.id = 'dlg-' + name;
    dialog.className = 'v3-dialog v3-dialog--view';
    dialog.setAttribute('aria-labelledby', name + '-title');
    dialog.setAttribute('aria-describedby', name + '-text');
    const command = name === 'reauth-command';
    const title = command
      ? L('Sign in again to continue', 'Đăng nhập lại để tiếp tục')
      : L('Sign in again to change a secret', 'Đăng nhập lại để thay đổi khoá bí mật');
    const why = command
      ? L('Proposed rule, awaiting the owner: this command needs a sign-in made in the last 15 minutes. Nothing was sent.', 'Quy tắc đề xuất, đang chờ chủ sở hữu: lệnh này cần lần đăng nhập trong vòng 15 phút gần nhất. Chưa có gì được gửi.')
      : L('The server accepts a secret only from a sign-in made in the last 15 minutes. Nothing was saved.', 'Máy chủ chỉ nhận khoá bí mật từ lần đăng nhập trong vòng 15 phút gần nhất. Chưa có gì được lưu.');
    const next = L('What you typed is not kept. You will return to the console start page: open this screen again and enter it again.', 'Nội dung bạn đã nhập không được giữ lại. Bạn sẽ quay về trang đầu của bảng điều khiển: mở lại màn hình này và nhập lại.');
    dialog.innerHTML = `
      <div class="v3-dialog__header"><h2 id="${name}-title">${title}</h2></div>
      <div class="v3-body">
        <div id="${name}-text" class="c-stack">
          <p>${why}</p>
          <p>${next}</p>
        </div>
      </div>
      <div class="v3-form__footer">
        <button type="button" class="v3-btn" data-close autofocus>${L('Cancel', 'Huỷ')}</button>
        <a class="v3-btn v3-btn--primary" href="${url('01-sign-in.html')}">${L('Sign in again', 'Đăng nhập lại')}</a>
      </div>`;
    body.appendChild(dialog);
  }

  /* <div data-secret="slot" data-label-text-en …> renders one write-only field; nothing is prefilled. */
  function secretFields() {
    if (content === 'empty') for (const input of document.querySelectorAll('[data-blank-empty]')) input.value = '';
    document.querySelectorAll('[data-secret]').forEach((host, index) => {
      const configured = host.dataset.configured !== 'false' && content !== 'empty';
      const id = `secret-${host.dataset.secret}-${index}`;
      const invalid = content === 'invalid' && host.dataset.invalid !== undefined;
      /* data-once: a value sent with one request and kept nowhere, so it has no stored status. */
      const once = host.dataset.once !== undefined;
      const status = once
        ? L('Used for this request only', 'Chỉ dùng cho yêu cầu này')
        : configured
          ? L(`Configured · last rotated ${host.dataset.rotated}`, `Đã cấu hình · đổi lần cuối ${host.dataset.rotated}`)
          : L('Not configured', 'Chưa cấu hình');
      const hint = once
        ? L('Sent in the request body, never in the address. Not stored or shown.', 'Gửi trong nội dung yêu cầu, không nằm trên địa chỉ. Không lưu và không hiển thị lại.')
        : configured
          ? L('Leave blank to keep the current one. The stored value is never shown.', 'Để trống để giữ khoá hiện tại. Giá trị đã lưu không bao giờ được hiển thị.')
          : L('Required for the first save. It is not shown again after saving.', 'Bắt buộc ở lần lưu đầu tiên. Sau khi lưu sẽ không hiển thị lại.');
      host.className = 'v3-field';
      host.innerHTML = `
        <label class="c-field-label" for="${id}">${L(host.dataset.en, host.dataset.vi)}</label>
        <p id="${id}-status" class="c-secret-status">${status}</p>
        <input class="v3-input" id="${id}" type="password" autocomplete="new-password" spellcheck="false" autocapitalize="off"
          data-secret-input aria-describedby="${id}-status ${id}-hint${invalid ? ` ${id}-error` : ''}"${invalid ? ' aria-invalid="true"' : ''}>
        <p id="${id}-hint" class="c-hint">${hint}</p>
        ${invalid ? `<p id="${id}-error" class="v3-field-error">${L('The server could not validate this value. The working one is still in use. Type it again.', 'Máy chủ không xác thực được giá trị này. Khoá đang dùng vẫn giữ nguyên. Hãy nhập lại.')}</p>` : ''}`;
    });
  }

  /* The form keeps the unsaved draft until the operator chooses the current values. A form that
     matches the server again cannot publish until something changes. */
  function staleForm() {
    if (!newer || !cfg.stale) return;
    const current = content === 'stale-current';
    for (const [selector, , , yours, theirs] of cfg.stale.rows) {
      const field = document.querySelector(selector);
      field.value = current || !NEWER.includes(content) ? theirs : yours;
      if (!current) continue;
      field.form.querySelectorAll('[data-go="success"]').forEach((button) => {
        button.disabled = true;
        field.form.addEventListener('input', () => (button.disabled = false), { once: true });
      });
    }
  }

  function applyStates() {
    const matches = (list) => list.split(' ').some((name) => tokens.includes(name));
    document.querySelectorAll('[data-when]').forEach((el) => (el.hidden = !matches(el.dataset.when)));
    document.querySelectorAll('[data-unless]').forEach((el) => {
      if (matches(el.dataset.unless)) el.hidden = true;
    });
    /* A hidden option stays selected in a select; move to the first one the state shows. */
    document.querySelectorAll('select').forEach((select) => {
      if (select.selectedOptions[0]?.hidden) select.selectedIndex = [...select.options].findIndex((o) => !o.hidden);
    });
    if (hideOn.includes(content)) document.querySelectorAll('[data-content]').forEach((el) => (el.hidden = true));
    if (content === 'invalid') {
      document.querySelectorAll('[data-invalid-field]').forEach((el) => el.setAttribute('aria-invalid', 'true'));
    }
  }

  function prototypeControls(main) {
    const details = document.createElement('details');
    details.className = 'c-proto';
    const option = (value, en, vi, selected) =>
      `<option value="${value}"${value === selected ? ' selected' : ''} data-vi="${esc(vi)}">${esc(en)}</option>`;
    details.innerHTML = `<summary>${L('Prototype state', 'Trạng thái bản mẫu')}</summary>
      <div class="c-proto__row">
        <label>${L('State', 'Trạng thái')} <select data-proto="state">${states.map((s) => option(s, ...STATE_LABELS[s], state)).join('')}</select></label>
        <label>${L('Theme', 'Giao diện')} <select data-proto="theme">${option('', 'System', 'Theo hệ thống', theme)}${option('light', 'Light', 'Sáng', theme)}${option('dark', 'Dark', 'Tối', theme)}</select></label>
        <label>${L('Language', 'Ngôn ngữ')} <select data-proto="lang">${option('en', 'English', 'English', lang)}${option('vi', 'Tiếng Việt', 'Tiếng Việt', lang)}</select></label>
        <a href="${url('index.html')}">${L('All screens', 'Tất cả màn hình')}</a>
      </div>`;
    main.appendChild(details);
  }

  function setParam(key, value) {
    const q = new URLSearchParams(location.search);
    if (value && value !== 'default') q.set(key, value);
    else q.delete(key);
    discardSecrets();
    location.search = q.toString();
  }

  function translate() {
    document.documentElement.lang = lang;
    if (lang !== 'vi') return;
    document.querySelectorAll('[data-vi]:not([data-secret])').forEach((el) => (el.textContent = el.dataset.vi));
    document.querySelectorAll('[data-label-vi]').forEach((el) => el.setAttribute('aria-label', el.dataset.labelVi));
  }

  /* A publish from any screen after a 412 lands on the revision after the newer one. A page's
     `carry` hands the values it published to the outcome screen. */
  function advance(next) {
    const extra = [];
    if (cfg.carry && next === 'success') extra.push(cfg.carry());
    if (newer && next === 'success') next = 'stale-published';
    else if (newer && next !== 'default' && !next.startsWith('stale')) extra.push('after=stale');
    else if (cfg.after?.[content] && next !== 'default') extra.push(`after=${cfg.after[content]}`);
    const target = url(here, next);
    location.assign(extra.length ? target + (target.includes('?') ? '&' : '?') + extra.join('&') : target);
  }

  function openDialog(name, opener) {
    const dialog = document.getElementById('dlg-' + name);
    if (!dialog) return;
    discardSecrets();
    dialog.showModal();
    dialog.addEventListener(
      'close',
      () => {
        discardSecrets();
        if (state === name) history.replaceState(null, '', url(here, content));
        (opener || document.querySelector(`[data-opens="${name}"], [data-returns~="${name}"]`) || document.getElementById('content')).focus();
      },
      { once: true },
    );
  }

  function init() {
    const main = document.getElementById('content');
    if (theme) document.documentElement.dataset.theme = theme;
    if (body.dataset.nav) buildShell(main);
    sharedStates(main);
    reauthDialog('reauth');
    reauthDialog('reauth-command');
    secretFields();
    prototypeControls(main);
    applyStates();
    staleForm();
    translate();
    document.querySelectorAll('a[data-keep]').forEach((a) => (a.href = url(a.getAttribute('href'), a.dataset.keep)));

    document.addEventListener('click', (event) => {
      const el = event.target.closest('[data-go],[data-opens],[data-close],[data-toggle-lang],[data-toggle-theme]');
      if (!el) return;
      if (el.dataset.go !== undefined) {
        discardSecrets();
        advance(el.dataset.go);
      } else if (el.dataset.opens) openDialog(el.dataset.opens, el);
      else if (el.dataset.close !== undefined) el.closest('dialog').close();
      else if (el.dataset.toggleLang !== undefined) setParam('lang', lang === 'vi' ? '' : 'vi');
      else setParam('theme', (theme || (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light')) === 'dark' ? 'light' : 'dark');
    });
    document.querySelectorAll('[data-proto]').forEach((select) =>
      select.addEventListener('change', () => setParam(select.dataset.proto, select.value)),
    );
    document.querySelectorAll('form').forEach((form) => form.addEventListener('submit', (e) => e.preventDefault()));
    window.addEventListener('pagehide', discardSecrets);

    if (dialogState) openDialog(state, null);
    else {
      const target = [...document.querySelectorAll('[data-focus]')].find((el) => !el.closest('[hidden]'));
      if (target) target.focus({ preventScroll: true });
    }
    body.dataset.ready = state;
  }

  init();
})();
