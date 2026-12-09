(function () {
    'use strict';

    // Инъекция только на страницах сообщества Steam
    if (!location.hostname || (!location.hostname.endsWith('steamcommunity.com') && !location.hostname.endsWith('steampowered.com'))) {
        return;
    }

    function ensureStyles() {
        if (!document.getElementById('swb-styles')) {
            injectStyles();
        }
    }

    if (window.swb && window.swb.__installed) {
        try {
            ensureStyles();
            window.swb.refresh();
        } catch (e) { /* ignore */ }
        return;
    }

    // В новом интерфейсе Steam у элементов хешированные имена классов,
    // поэтому опираемся на ссылки с filedetails и размеры карточек.
    var labels = {
        add: '＋ Добавить',
        added: 'В корзине',
        addWithDeps: 'Добавить с зависимостями',
        addCollection: 'Добавить всю коллекцию',
        collection: 'Коллекция',
        required: 'Требует',
        inCart: 'В корзине',
        toastAdded: 'Добавлено модов: {0}',
        toastRemoved: 'Удалено из корзины',
        toastError: 'Ошибка: {0}',
        toastCollection: 'Коллекция добавлена',
        openCart: 'Открыть корзину',
        cart: 'Корзина',
        hintAdd: 'Нажмите «＋ Добавить» на карточке мода, чтобы добавить его в корзину.',
        unknownGame: 'Не удалось определить игру',
        preview: '👁',
        previewTitle: 'Быстрый просмотр мода',
        mirror: '🌐 Зеркало',
        mirrorTitle: 'Открыть этот мод на зеркале (Skymods / веб)',
        drawerMirror: '🌐 Скачать с зеркала (Skymods)',
        drawerClose: 'Закрыть',
        drawerOpenPage: 'Открыть полную страницу',
        drawerLoading: 'Загрузка сведений о моде...'
    };

    var cart = {};
    var detectedAppId = 0;
    var observerTimer = null;
    var toastTimer = null;
    var detailPanel = null;
    var detailPanelId = 0;
    var detailPanelAppId = 0;

    function post(message) {
        try {
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage(message);
            }
        } catch (e) { /* ignore */ }
    }

    function detectAppId() {
        var pathMatch = location.pathname.match(/\/app\/(\d+)(?:\/|$)/i);
        if (pathMatch) {
            detectedAppId = parseInt(pathMatch[1], 10) || 0;
            return detectedAppId;
        }

        var query = new URLSearchParams(location.search);
        var fromQuery = parseInt(query.get('appid') || '0', 10);
        if (fromQuery) {
            detectedAppId = fromQuery;
            return detectedAppId;
        }

        if (detectedAppId) {
            return detectedAppId;
        }

        if (typeof window.g_AppID !== 'undefined' && window.g_AppID) {
            detectedAppId = parseInt(window.g_AppID, 10) || 0;
            return detectedAppId;
        }

        var links = document.querySelectorAll('a[href*="/app/"]');
        for (var i = 0; i < links.length; i++) {
            var match = (links[i].getAttribute('href') || '').match(/\/app\/(\d+)/i);
            if (match) {
                detectedAppId = parseInt(match[1], 10) || 0;
                if (detectedAppId) {
                    return detectedAppId;
                }
            }
        }

        if (detailPanelAppId) {
            detectedAppId = detailPanelAppId;
            return detectedAppId;
        }

        return 0;
    }

    function parseId(href) {
        if (!href) {
            return 0;
        }
        var match = href.match(/[?&]id=(\d+)/i);
        return match ? parseInt(match[1], 10) : 0;
    }

    function currentPageId() {
        return parseId(location.search) || parseId(location.href);
    }

    function isCollectionPage() {
        return !!document.querySelector('#CollectionItems, .collectionChildren, .collectionHeader, .collectionItem');
    }

    function collectRequiredItems() {
        var ids = [];
        var containers = document.querySelectorAll('#RequiredItems, .requiredItems, .requiredItemsContainer');
        for (var c = 0; c < containers.length; c++) {
            var links = containers[c].querySelectorAll('a[href*="filedetails"]');
            for (var i = 0; i < links.length; i++) {
                var id = parseId(links[i].getAttribute('href'));
                if (id && ids.indexOf(id) < 0) {
                    ids.push(id);
                }
            }
        }
        return ids;
    }

    function makeButton(text, title, onClick, extraClass) {
        var button = document.createElement('button');
        button.type = 'button';
        button.className = 'swb-btn ' + (extraClass || '');
        button.textContent = text;
        button.title = title || text;
        button.addEventListener('click', function (event) {
            event.preventDefault();
            event.stopPropagation();
            onClick(event);
        });
        return button;
    }

    function addMod(id, withDependencies, required) {
        if (!id) {
            return;
        }
        post({
            type: 'add',
            id: id,
            appId: detectAppId(),
            includeDependencies: !!withDependencies,
            required: required || []
        });
    }

    function openMirror(id) {
        if (!id) {
            return;
        }
        post({
            type: 'openMirror',
            id: id,
            appId: detectAppId()
        });
    }

    function refreshButtons() {
        var buttons = document.querySelectorAll('.swb-btn[data-mod-id]');
        for (var i = 0; i < buttons.length; i++) {
            var id = buttons[i].getAttribute('data-mod-id');
            if (id && cart[id]) {
                buttons[i].classList.add('swb-in-cart');
                if (buttons[i].getAttribute('data-kind') === 'add' && buttons[i].textContent !== labels.added) {
                    buttons[i].textContent = labels.added;
                }
            } else {
                buttons[i].classList.remove('swb-in-cart');
                if (buttons[i].getAttribute('data-kind') === 'add' && buttons[i].textContent !== labels.add) {
                    buttons[i].textContent = labels.add;
                }
            }
        }
    }

    function decorateCards() {
        var links = document.querySelectorAll('a[href*="filedetails"]');
        var count = 0;

        for (var i = 0; i < links.length; i++) {
            var link = links[i];
            if (link.getAttribute('data-swb-decorated') === '1') {
                if (link.querySelector('.swb-card-actions')) {
                    continue;
                }
            }

            // Карточка мода всегда содержит превью.
            if (!link.querySelector('img')) {
                continue;
            }

            // Мелкие превью в списках/рекомендациях не трогаем.
            var rect = link.getBoundingClientRect();
            if (rect.width < 140 || rect.height < 70) {
                continue;
            }

            // const создаёт отдельную привязку на каждой итерации: иначе все кнопки
            // замыкались бы на id последней карточки.
            const id = parseId(link.getAttribute('href'));
            if (!id) {
                continue;
            }

            link.setAttribute('data-swb-decorated', '1');
            if (getComputedStyle(link).position === 'static') {
                link.style.position = 'relative';
            }

            // Удаляем старый контейнер, если остался
            var oldHolder = link.querySelector('.swb-card-actions');
            if (oldHolder) {
                oldHolder.parentNode.removeChild(oldHolder);
            }

            var holder = document.createElement('div');
            holder.className = 'swb-card-actions';

            var previewButton = makeButton(labels.preview || '👁', labels.previewTitle || 'Быстрый просмотр', function () {
                openQuickDrawer(id);
            }, 'swb-preview');
            holder.appendChild(previewButton);

            var addButton = makeButton(labels.add, labels.add, function () { addMod(id, false, []); }, 'swb-add');
            addButton.setAttribute('data-mod-id', String(id));
            addButton.setAttribute('data-kind', 'add');
            holder.appendChild(addButton);

            link.appendChild(holder);
            count++;
        }

        return count;
    }

    function decorateDetailPage() {
        var id = currentPageId();
        if (!id || !document.body) {
            if (detailPanel && detailPanel.parentNode) {
                detailPanel.parentNode.removeChild(detailPanel);
            }
            detailPanel = null;
            detailPanelId = 0;
            return;
        }

        var existing = document.getElementById('swb-detail-panel');
        if (!detailPanel || !detailPanel.parentNode || !document.body.contains(detailPanel)) {
            if (existing) {
                detailPanel = existing;
            } else {
                detailPanel = document.createElement('div');
                detailPanel.id = 'swb-detail-panel';
                detailPanel.className = 'swb-detail-panel';
                document.body.appendChild(detailPanel);
                detailPanelId = 0;
            }
        }

        if (detailPanelId === id && detailPanel.children.length > 0) {
            updateDetailHint();
            return;
        }

        detailPanelId = id;
        detailPanel.innerHTML = '';

        var heading = document.createElement('div');
        heading.className = 'swb-detail-title';
        heading.textContent = 'Steam Workshop';
        detailPanel.appendChild(heading);

        var add = makeButton(labels.add, labels.add, function () { addMod(id, false, []); }, 'swb-primary');
        add.setAttribute('data-mod-id', String(id));
        add.setAttribute('data-kind', 'add');
        detailPanel.appendChild(add);

        var withDeps = makeButton(labels.addWithDeps, labels.addWithDeps, function () {
            addMod(id, true, collectRequiredItems());
        }, '');
        withDeps.setAttribute('data-mod-id', String(id));
        withDeps.setAttribute('data-kind', 'deps');
        detailPanel.appendChild(withDeps);

        if (isCollectionPage()) {
            var collection = makeButton(labels.addCollection, labels.addCollection, function () {
                post({ type: 'addCollection', id: id, appId: detectAppId() });
            }, 'swb-collection');
            collection.setAttribute('data-mod-id', String(id));
            collection.setAttribute('data-kind', 'collection');
            detailPanel.appendChild(collection);
        }

        var cartButton = makeButton(labels.openCart, labels.openCart, function () {
            post({ type: 'openCart' });
        }, 'swb-ghost');
        detailPanel.appendChild(cartButton);

        var hint = document.createElement('div');
        hint.className = 'swb-detail-hint';
        detailPanel.appendChild(hint);

        detailPanelAppId = detectAppId();
        updateDetailHint();
    }

    function updateDetailHint() {
        if (!detailPanel) {
            return;
        }

        var hint = detailPanel.querySelector('.swb-detail-hint');
        if (!hint) {
            return;
        }

        var required = collectRequiredItems();
        hint.textContent = required.length > 0 ? labels.required + ': ' + required.length : '';
    }

    function ensureCartFab() {
        if (!document.body || document.getElementById('swb-cart-fab')) {
            return;
        }

        var fab = document.createElement('button');
        fab.id = 'swb-cart-fab';
        fab.type = 'button';
        fab.className = 'swb-fab';
        fab.addEventListener('click', function (event) {
            event.preventDefault();
            event.stopPropagation();
            post({ type: 'openCart' });
        });
        document.body.appendChild(fab);
        updateCartFab();
    }

    function updateCartFab() {
        var fab = document.getElementById('swb-cart-fab');
        if (!fab) {
            return;
        }

        var count = Object.keys(cart).length;
        fab.textContent = (labels.cart || 'Корзина') + (count > 0 ? ': ' + count : '');
        fab.title = labels.openCart;
    }

    function maybeShowHint() {
        try {
            if (Object.keys(cart).length > 0) {
                return;
            }
            if (sessionStorage.getItem('swb-hint-shown') === '1') {
                return;
            }
            sessionStorage.setItem('swb-hint-shown', '1');
        } catch (e) {
            return;
        }

        setTimeout(function () { showToast(labels.hintAdd, 'ok'); }, 900);
    }

    function showToast(text, kind) {
        var toast = document.getElementById('swb-toast');
        if (!toast) {
            toast = document.createElement('div');
            toast.id = 'swb-toast';
            document.body.appendChild(toast);
        }

        toast.textContent = text;
        toast.className = 'swb-toast swb-toast-' + (kind || 'ok');
        toast.style.opacity = '1';
        toast.style.transform = 'translateY(0)';
        if (toastTimer) {
            clearTimeout(toastTimer);
        }
        toastTimer = setTimeout(function () {
            toast.style.opacity = '0';
            toast.style.transform = 'translateY(8px)';
        }, 3500);
    }

    function refresh() {
        ensureStyles();
        ensureCartFab();
        var decorated = decorateCards();
        decorateDetailPage();
        refreshButtons();
        updateCartFab();

        if (decorated > 0) {
            maybeShowHint();
        }
    }

    function scheduleRefresh() {
        if (observerTimer) {
            return;
        }
        observerTimer = setTimeout(function () {
            observerTimer = null;
            refresh();
        }, 250);
    }

    var drawerOverlay = null;
    var quickDrawer = null;

    function ensureDrawer() {
        if (quickDrawer && drawerOverlay) {
            return;
        }

        drawerOverlay = document.createElement('div');
        drawerOverlay.id = 'swb-drawer-overlay';
        drawerOverlay.className = 'swb-drawer-overlay';
        drawerOverlay.addEventListener('click', closeQuickDrawer);
        document.body.appendChild(drawerOverlay);

        quickDrawer = document.createElement('div');
        quickDrawer.id = 'swb-quick-drawer';
        quickDrawer.className = 'swb-quick-drawer';
        document.body.appendChild(quickDrawer);
    }

    function closeQuickDrawer() {
        if (!quickDrawer || !drawerOverlay) {
            return;
        }
        quickDrawer.classList.remove('swb-drawer-open');
        drawerOverlay.classList.remove('swb-overlay-open');
    }

    function openQuickDrawer(id) {
        if (!id) {
            return;
        }
        ensureDrawer();

        drawerOverlay.classList.add('swb-overlay-open');
        quickDrawer.classList.add('swb-drawer-open');
        quickDrawer.innerHTML = '<div class="swb-drawer-header"><div class="swb-drawer-title">' +
            (labels.drawerLoading || 'Загрузка сведений о моде...') + '</div><button class="swb-drawer-close" type="button">×</button></div>' +
            '<div class="swb-drawer-body"><div class="swb-drawer-loading">⏳ ' + (labels.drawerLoading || 'Загрузка...') + '</div></div>';

        quickDrawer.querySelector('.swb-drawer-close').addEventListener('click', closeQuickDrawer);

        var url = '/sharedfiles/filedetails/?id=' + id;
        fetch(url)
            .then(function (res) { return res.text(); })
            .then(function (html) {
                var parser = new DOMParser();
                var doc = parser.parseFromString(html, 'text/html');

                var title = (doc.querySelector('.workshopItemTitle') || {}).textContent || ('Mod #' + id);
                var author = (doc.querySelector('.friendBlockContent') || doc.querySelector('.breadcrumbs a:last-child') || {}).textContent || '';
                var descEl = doc.querySelector('.workshopItemDescription');
                var descHtml = descEl ? descEl.innerHTML : '';
                var mainImg = (doc.querySelector('#previewImageMain') || doc.querySelector('#previewImage') || doc.querySelector('.workshopItemPreviewImageMain img') || {}).src || '';

                var stats = '';
                var statsContainer = doc.querySelector('.detailsStatsContainerRight');
                if (statsContainer) {
                    stats = statsContainer.innerText.trim();
                }

                var reqIds = [];
                var reqLinks = doc.querySelectorAll('#RequiredItems a[href*="id="], .requiredItemsContainer a[href*="id="]');
                for (var r = 0; r < reqLinks.length; r++) {
                    var rid = parseId(reqLinks[r].getAttribute('href'));
                    if (rid && rid !== id && reqIds.indexOf(rid) === -1) {
                        reqIds.push(rid);
                    }
                }

                renderDrawerContent(id, title.trim(), author.trim(), mainImg, descHtml, stats, reqIds);
            })
            .catch(function (err) {
                quickDrawer.innerHTML = '<div class="swb-drawer-header"><div class="swb-drawer-title">Ошибка</div><button class="swb-drawer-close" type="button">×</button></div>' +
                    '<div class="swb-drawer-body"><div class="swb-drawer-error">Не удалось загрузить данные мода: ' + (err.message || err) + '</div></div>';
                quickDrawer.querySelector('.swb-drawer-close').addEventListener('click', closeQuickDrawer);
            });
    }

    function renderDrawerContent(id, title, author, mainImg, descHtml, stats, requiredIds) {
        if (!quickDrawer) {
            return;
        }

        var inCartNow = !!cart[String(id)];
        var headerHtml = '<div class="swb-drawer-header">' +
            '<div class="swb-drawer-title-group">' +
            '<div class="swb-drawer-title">' + escapeHtml(title) + '</div>' +
            (author ? '<div class="swb-drawer-author">Автор: ' + escapeHtml(author) + '</div>' : '') +
            '</div>' +
            '<button class="swb-drawer-close" type="button" title="' + (labels.drawerClose || 'Закрыть') + '">×</button>' +
            '</div>';

        var bodyHtml = '<div class="swb-drawer-body">' +
            (mainImg ? '<div class="swb-drawer-preview"><img src="' + escapeHtml(mainImg) + '" alt="preview" /></div>' : '') +
            (stats ? '<div class="swb-drawer-stats">' + escapeHtml(stats).replace(/\n/g, ' • ') + '</div>' : '') +
            (requiredIds.length > 0 ? '<div class="swb-drawer-req-warn">⚠️ ' + labels.required + ': ' + requiredIds.length + ' модов</div>' : '') +
            '<div class="swb-drawer-desc">' + descHtml + '</div>' +
            '</div>';

        var footerHtml = '<div class="swb-drawer-footer">' +
            '<button type="button" class="swb-btn swb-primary swb-drawer-add-btn ' + (inCartNow ? 'swb-in-cart' : '') + '">' +
            (inCartNow ? labels.added : labels.add) + '</button>' +
            (requiredIds.length > 0 ? '<button type="button" class="swb-btn swb-drawer-deps-btn">' + labels.addWithDeps + '</button>' : '') +
            '<a href="/sharedfiles/filedetails/?id=' + id + '" class="swb-btn swb-ghost swb-drawer-link-btn">' + (labels.drawerOpenPage || 'Открыть полную страницу') + '</a>' +
            '</div>';

        quickDrawer.innerHTML = headerHtml + bodyHtml + footerHtml;

        quickDrawer.querySelector('.swb-drawer-close').addEventListener('click', closeQuickDrawer);

        var addBtn = quickDrawer.querySelector('.swb-drawer-add-btn');
        if (addBtn) {
            addBtn.addEventListener('click', function () {
                addMod(id, false, []);
                addBtn.textContent = labels.added;
                addBtn.classList.add('swb-in-cart');
            });
        }

        var depsBtn = quickDrawer.querySelector('.swb-drawer-deps-btn');
        if (depsBtn) {
            depsBtn.addEventListener('click', function () {
                addMod(id, true, requiredIds);
                depsBtn.textContent = labels.added;
                depsBtn.classList.add('swb-in-cart');
            });
        }
    }

    function escapeHtml(str) {
        if (!str) return '';
        return String(str).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    }

    function injectStyles() {
        if (document.getElementById('swb-styles')) {
            return;
        }

        var style = document.createElement('style');
        style.id = 'swb-styles';
        style.textContent = [
            '.swb-card-actions{position:absolute;top:6px;right:6px;display:flex;gap:4px;z-index:2147482200}',
            '.swb-btn{font:600 11px/1.2 "Segoe UI",Arial,sans-serif;color:#eaf6ff;background:#2a475e;border:1px solid #66c0f4;border-radius:5px;padding:5px 8px;cursor:pointer;opacity:.96;white-space:nowrap;box-shadow:0 2px 8px rgba(0,0,0,.5)}',
            '.swb-btn:hover{background:#3a6a8e;opacity:1}',
            '.swb-btn.swb-in-cart{background:#1f4d33;border-color:#6fcf97;color:#d8ffe8}',
            '.swb-btn.swb-collection{background:#3d2f52;border-color:#b28be0;color:#f0e7ff}',
            '.swb-btn.swb-ghost{background:transparent;border-color:#3a4a5c;color:#98a8b8}',
            '.swb-btn.swb-preview{background:#1e293b;border-color:#38bdf8;color:#e0f2fe;font-size:12px;padding:5px 7px}',
            '.swb-btn.swb-preview:hover{background:#0284c7}',
            '.swb-btn.swb-mirror-btn{background:#2a2438;border-color:#bb86fc;color:#e8d5ff}',
            '.swb-btn.swb-mirror-btn:hover{background:#3f3256;border-color:#d4b3ff;color:#ffffff}',
            '.swb-drawer-mirror-btn{background:#2a2438;border-color:#bb86fc;color:#e8d5ff}',
            '.swb-drawer-mirror-btn:hover{background:#3f3256}',
            '.swb-drawer-overlay{position:fixed;inset:0;background:rgba(0,0,0,.6);z-index:2147483000;opacity:0;pointer-events:none;transition:opacity .25s ease}',
            '.swb-drawer-overlay.swb-overlay-open{opacity:1;pointer-events:auto}',
            '.swb-quick-drawer{position:fixed;top:0;right:0;bottom:0;width:480px;max-width:92vw;background:#151c25;border-left:1px solid #2a3644;z-index:2147483001;display:flex;flex-direction:column;box-shadow:-8px 0 32px rgba(0,0,0,.7);transform:translateX(100%);transition:transform .25s cubic-bezier(0.16,1,0.3,1);font-family:"Segoe UI",Arial,sans-serif}',
            '.swb-quick-drawer.swb-drawer-open{transform:translateX(0)}',
            '.swb-drawer-header{padding:14px 18px;border-bottom:1px solid #2a3644;display:flex;align-items:flex-start;justify-content:space-between;background:#1b2430}',
            '.swb-drawer-title-group{flex:1;margin-right:12px}',
            '.swb-drawer-title{font-size:15px;font-weight:700;color:#eaf6ff;line-height:1.3}',
            '.swb-drawer-author{font-size:12px;color:#8ba2b9;margin-top:3px}',
            '.swb-drawer-close{background:transparent;border:0;color:#8ba2b9;font-size:22px;line-height:1;cursor:pointer;padding:2px 6px;border-radius:4px}',
            '.swb-drawer-close:hover{color:#fff;background:rgba(255,255,255,.1)}',
            '.swb-drawer-body{flex:1;overflow-y:auto;padding:16px 18px;color:#c6d4df;font-size:13px;line-height:1.5}',
            '.swb-drawer-preview img{width:100%;max-height:240px;object-fit:cover;border-radius:6px;border:1px solid #2a3644;margin-bottom:12px}',
            '.swb-drawer-stats{font-size:11px;color:#8ba2b9;background:#10151c;padding:8px 10px;border-radius:6px;margin-bottom:12px;border:1px solid #1f2937}',
            '.swb-drawer-req-warn{background:#382814;border:1px solid #d29922;color:#fde047;padding:8px 12px;border-radius:6px;font-size:12px;font-weight:600;margin-bottom:12px}',
            '.swb-drawer-desc{word-break:break-word;font-size:12px;line-height:1.6}',
            '.swb-drawer-footer{padding:12px 18px;border-top:1px solid #2a3644;display:flex;gap:8px;background:#1b2430;flex-wrap:wrap}',
            '.swb-drawer-footer .swb-btn{padding:8px 14px;font-size:12px;box-shadow:none}',
            '.swb-drawer-loading,.swb-drawer-error{padding:32px 16px;text-align:center;color:#8ba2b9;font-size:14px}',
            '.swb-detail-panel{position:fixed;top:84px;right:18px;z-index:2147482100;display:flex;flex-direction:column;gap:6px;width:236px;background:#151c25;border:1px solid #2a3644;border-radius:8px;padding:10px;box-shadow:0 12px 32px rgba(0,0,0,.55)}',
            '.swb-detail-panel .swb-btn{width:100%;text-align:center;box-shadow:none}',
            '.swb-detail-title{font:600 12px "Segoe UI",Arial,sans-serif;color:#98a8b8}',
            '.swb-detail-hint{font:11px "Segoe UI",Arial,sans-serif;color:#6c7a89}',
            '.swb-btn.swb-primary{background:#2a475e;border-color:#66c0f4}',
            '.swb-fab{position:fixed;right:18px;bottom:18px;z-index:2147482300;background:#2a475e;color:#eaf6ff;border:1px solid #66c0f4;border-radius:999px;padding:10px 16px;font:600 13px "Segoe UI",Arial,sans-serif;cursor:pointer;box-shadow:0 8px 24px rgba(0,0,0,.45)}',
            '.swb-fab:hover{background:#3a6a8e}',
            '#swb-toast{position:fixed;left:18px;bottom:18px;z-index:2147483647;max-width:420px;background:#151c25;color:#e7eef6;border:1px solid #3a4a5c;border-left:4px solid #6fcf97;border-radius:8px;padding:11px 14px;font:13px "Segoe UI",Arial,sans-serif;box-shadow:0 8px 28px rgba(0,0,0,.45);opacity:0;transform:translateY(8px);transition:opacity .2s,transform .2s}',
            '.swb-toast-error{border-left-color:#e06c6c}',
            '.swb-toast-ok{border-left-color:#6fcf97}'
        ].join('\n');
        document.head.appendChild(style);
    }

    window.swb = {
        __installed: true,
        setLabels: function (value) {
            if (!value) { return; }
            for (var key in value) {
                if (Object.prototype.hasOwnProperty.call(value, key)) {
                    labels[key] = value[key];
                }
            }
            refresh();
        },
        setCart: function (items) {
            cart = {};
            if (items && items.length) {
                for (var i = 0; i < items.length; i++) {
                    cart[String(items[i].id)] = items[i];
                }
            }
            refreshButtons();
            updateCartFab();
        },
        setAppId: function (value) {
            var parsed = parseInt(value || 0, 10) || 0;
            if (parsed) {
                detectedAppId = parsed;
            }
        },
        showToast: showToast,
        refresh: refresh
    };

    injectStyles();
    refresh();

    document.addEventListener('DOMContentLoaded', function () {
        injectStyles();
        refresh();
    });

    var scrollRestored = false;
    function saveScroll() {
        try {
            var key = 'swb_scroll_' + location.pathname + location.search;
            sessionStorage.setItem(key, String(window.scrollY));
        } catch (e) { /* ignore */ }
    }

    function restoreScroll() {
        if (scrollRestored) return;
        try {
            var key = 'swb_scroll_' + location.pathname + location.search;
            var val = sessionStorage.getItem(key);
            if (val) {
                var y = parseInt(val, 10);
                if (y > 0) {
                    scrollRestored = true;
                    setTimeout(function () {
                        window.scrollTo(0, y);
                    }, 150);
                }
            }
        } catch (e) { /* ignore */ }
    }

    window.addEventListener('beforeunload', saveScroll);
    window.addEventListener('pageshow', function () {
        ensureStyles();
        refresh();
    });
    window.addEventListener('popstate', function () {
        ensureStyles();
        refresh();
    });
    window.addEventListener('scroll', function () {
        scheduleRefresh();
        saveScroll();
    }, { passive: true });
    window.addEventListener('resize', scheduleRefresh);

    var observer = new MutationObserver(function () {
        scheduleRefresh();
        restoreScroll();
    });
    function startObserver() {
        if (!document.body) {
            return;
        }
        observer.observe(document.body, { childList: true, subtree: true });
    }

    if (document.body) {
        startObserver();
    } else {
        document.addEventListener('DOMContentLoaded', startObserver);
    }

    post({ type: 'ready' });
})();
