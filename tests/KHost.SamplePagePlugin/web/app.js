// The sample page: reads the count from the plugin, adds to it, and polls so another tab's change shows here too.
(function () {
    'use strict';

    const count = document.getElementById('count');
    const error = document.getElementById('error');

    function show(state) {
        count.textContent = String(state.count);
        error.hidden = true;
    }

    function fail(e) {
        error.textContent = e.message;
        error.hidden = false;
    }

    function refresh() {
        return khost.json('count').then(show, fail);
    }

    function add(by) {
        return khost.json('count', { json: { by } }).then(show, fail);
    }

    document.getElementById('add').addEventListener('click', () => add(1));
    document.getElementById('add-ten').addEventListener('click', () => add(10));
    document.getElementById('close').addEventListener('click', () => khost.close());

    refresh();
    setInterval(refresh, 5000);
})();
