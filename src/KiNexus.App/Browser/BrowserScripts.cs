namespace KiNexus.App.Browser;

/// <summary>JavaScript, das im KI-Browser läuft. Liest nur und markiert Elemente mit Nummern (data-kn), ändert die Seite sonst nicht.</summary>
internal static class BrowserScripts
{
    /// <summary>
    /// Liest die Seite: Text und alle sichtbaren, bedienbaren Elemente. Die Nummern bleiben stabil (ein Element behält seine Nummer),
    /// damit „klicken(5)“ auch nach erneutem Lesen dasselbe trifft.
    /// </summary>
    public const string Read = """
        (() => {
          window.__knNext = window.__knNext || 1;
          const selector = 'a[href], button, input:not([type=hidden]), select, textarea, summary, [role=button], [role=link], [role=checkbox], [role=tab], [role=menuitem], [role=option], [contenteditable=true], [onclick]';
          const visible = el => {
            const r = el.getBoundingClientRect();
            if (r.width < 2 || r.height < 2) return false;
            const s = getComputedStyle(el);
            return s.visibility !== 'hidden' && s.display !== 'none' && s.opacity !== '0';
          };
          const sensitiveName = /pass|kennw|card|karte|cc-|cvc|cvv|iban|kontonummer|security.?code|pin\b/i;
          const elements = [];
          for (const el of document.querySelectorAll(selector)) {
            if (!visible(el) || el.disabled) continue;
            if (!el.dataset.kn) el.dataset.kn = String(window.__knNext++);
            const tag = el.tagName.toLowerCase();
            const type = (el.getAttribute('type') || '').toLowerCase();
            let kind = tag === 'a' ? 'link' : tag === 'input' ? 'input:' + (type || 'text') : tag === 'select' ? 'select' : tag === 'textarea' ? 'textarea'
              : (el.getAttribute('role') || tag);
            if (tag === 'button' || type === 'submit' || type === 'button') kind = type === 'submit' ? 'input:submit' : 'button';
            const label = (el.getAttribute('aria-label') || el.innerText || el.getAttribute('placeholder') || el.getAttribute('title')
              || el.getAttribute('alt') || el.getAttribute('name') || (type === 'submit' ? el.value : '') || '').replace(/\s+/g, ' ').trim().slice(0, 120);
            let value = '';
            if (tag === 'select') value = el.options[el.selectedIndex] ? el.options[el.selectedIndex].text : '';
            else if (type === 'checkbox' || type === 'radio') value = el.checked ? 'an' : 'aus';
            else if ((tag === 'input' || tag === 'textarea') && type !== 'password') value = (el.value || '').slice(0, 60);
            const auto = (el.getAttribute('autocomplete') || '').toLowerCase();
            const sensitive = type === 'password' || auto.startsWith('cc-') || auto.includes('password')
              || ((tag === 'input' || tag === 'textarea') && sensitiveName.test((el.name || '') + ' ' + (el.id || '') + ' ' + label));
            const r = el.getBoundingClientRect();
            const inView = r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth;
            elements.push({ n: Number(el.dataset.kn), kind, label, value, sensitive, inView });
          }
          // Was gerade sichtbar ist, zuerst (die KI bekommt nur einen Teil der Liste).
          elements.sort((a, b) => (b.inView - a.inView) || (a.n - b.n));
          const text = (document.body ? document.body.innerText : '').replace(/\n{3,}/g, '\n\n').trim();
          return JSON.stringify({ url: location.href, title: document.title, text, elements });
        })()
        """;

    /// <summary>Mitte eines Elements in CSS-Pixeln (scrollt es vorher ins Bild). "null", wenn es fehlt.</summary>
    public static string Center(int number) => $$"""
        (() => {
          const el = document.querySelector('[data-kn="{{number}}"]');
          if (!el) return 'null';
          el.scrollIntoView({ block: 'center', inline: 'center' });
          const r = el.getBoundingClientRect();
          return JSON.stringify({ x: r.left + r.width / 2, y: r.top + r.height / 2, tag: el.tagName.toLowerCase() });
        })()
        """;

    /// <summary>Fokus auf ein Feld, alten Inhalt markieren (Tippen ersetzt ihn). Bei select: Option per Text wählen.</summary>
    public static string Focus(int number) => $$"""
        (() => {
          const el = document.querySelector('[data-kn="{{number}}"]');
          if (!el) return 'missing';
          el.scrollIntoView({ block: 'center' });
          el.focus();
          if (el.select) { try { el.select(); } catch (e) {} }
          else if (el.isContentEditable) { const r = document.createRange(); r.selectNodeContents(el); const s = getSelection(); s.removeAllRanges(); s.addRange(r); }
          return el.tagName.toLowerCase();
        })()
        """;

    public static string SelectOption(int number, string text) => $$"""
        (() => {
          const el = document.querySelector('[data-kn="{{number}}"]');
          if (!el) return 'missing';
          const wanted = {{System.Text.Json.JsonSerializer.Serialize(text)}}.toLowerCase();
          const option = [...el.options].find(o => o.text.toLowerCase().includes(wanted) || o.value.toLowerCase() === wanted);
          if (!option) return 'Optionen: ' + [...el.options].map(o => o.text).join(' | ');
          el.value = option.value;
          el.dispatchEvent(new Event('input', { bubbles: true }));
          el.dispatchEvent(new Event('change', { bubbles: true }));
          return 'gewählt: ' + option.text;
        })()
        """;

    public const string Viewport = "JSON.stringify({ w: window.innerWidth, h: window.innerHeight })";

    public static string Scroll(bool down) => $"window.scrollBy(0, {(down ? "" : "-")}Math.round(window.innerHeight * 0.8)); 'ok'";
}
