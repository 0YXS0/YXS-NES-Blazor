/* ============================================================
   uiScroll.js — Blazor 列表组件的通用滚动助手
   供 RomList 等组件在渲染后把「当前选中项」定位到可视区。
   ============================================================ */
(function () {
    'use strict';

    /**
     * 把容器内首个匹配 selector 的元素滚动到可视区。
     * @param {Element} container 滚动容器（Blazor ElementReference）
     * @param {string} selector 目标元素选择器
     * @param {string} [block] scrollIntoView 的 block 对齐方式，默认 'nearest'
     * @returns {boolean} false = 容器当前不可见，调用方应保留待办稍后重试；
     *                    true  = 容器可见，已处理或无需处理。
     */
    window.scrollIntoViewIn = function (container, selector, block) {
        if (!container || !selector) return false;

        // 移动端抽屉关闭时为 visibility:hidden；隐藏容器不滚动，避免带动文档滚动
        const style = window.getComputedStyle(container);
        if (style.display === 'none' || style.visibility === 'hidden' || container.clientHeight === 0)
            return false;

        const target = container.querySelector(selector);
        if (target) {
            target.scrollIntoView({
                block: block || 'nearest',
                inline: 'nearest',
                behavior: 'auto'
            });
        }
        return true;
    };
})();
