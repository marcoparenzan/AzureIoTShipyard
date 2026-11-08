// Only browser APIs live here; filtering and UI state belong to the component.
export class LogPanel {
    constructor(element) {
        this.element = element;
    }

    scrollToTail() {
        if (this.element) {
            this.element.scrollTop = this.element.scrollHeight;
        }
    }

    async copy(text) {
        try {
            if (!this.element || !globalThis.navigator?.clipboard?.writeText) return false;
            await globalThis.navigator.clipboard.writeText(text);
            return true;
        } catch {
            // Return failure so the component can display an accessible error.
            return false;
        }
    }

    dispose() {
        this.element = null;
    }
}

export function create(element) {
    return new LogPanel(element);
}
