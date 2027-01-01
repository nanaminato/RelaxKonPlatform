import { Component, Input } from '@angular/core';

@Component({
  selector: 'app-icon',
  template: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path [attr.d]="paths[name] || paths[\'package\']" /></svg>',
  styles: [':host { display: inline-flex; width: 1.2em; height: 1.2em; flex-shrink: 0; vertical-align: -.2em; } svg { width: 100%; height: 100%; }'],
})
export class Icon {
  @Input() name = 'package';
  readonly paths: Record<string, string> = {
    folder: 'M3 7h7l2 2h9v11H3z M3 7V4h7l2 3',
    code: 'm8 7-5 5 5 5 m8-10 5 5-5 5 m-3-14-2 18',
    server: 'M4 3h16v7H4z M4 14h16v7H4z M7 6h.01 M7 17h.01 M11 6h6 M11 17h6',
    package: 'm12 3 9 5v9l-9 5-9-5V8z M3 8l9 5 9-5 M12 13v9 M7.5 5.5l9 5',
    check: 'm5 12 4 4L19 6',
    search: 'M10 3a7 7 0 1 0 0 14 7 7 0 0 0 0-14 m5 12 6 6',
    play: 'm8 4 12 8-12 8z',
    stop: 'M6 6h12v12H6z',
    shield: 'm12 3 8 3v6c0 5-8 9-8 9s-8-4-8-9V6z m-4 9 3 3 5-6',
    log: 'M4 4h16v16H4z m3 4 3 3-3 3 m6 1h4',
    history: 'M3 11a9 9 0 1 1 3 8 M3 4v7h7 M12 7v5l3 2',
    info: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18 M12 11v6 M12 7h.01',
    monitor: 'M3 4h18v13H3z M8 21h8 M12 17v4',
    close: 'M6 6l12 12 M18 6 6 18',
    box: 'M3 8h18v3H3z M5 11v9h14v-9 M10 15h4',
    filter: 'M3 5h18 M7 12h10 M10 19h4',
    windows: 'm3 5 8-1v7H3z m10-1 8-1v8h-8z M3 13h8v7l-8-1z M13 13h8v8l-8-1z',
    linux: 'M9 10V6a3 3 0 0 1 6 0v4l4 8-4 3-3-2-3 2-4-3z M10 7h.01 M14 7h.01 M10 11h4',
    apple: 'M13 5c0-2 2-3 3-3 0 2-1 3-3 3 M12 7c-5-3-9 2-7 7 2 6 4 8 7 6 3 2 5 0 7-5-3-1-4-5-1-7-2-2-4-2-6-1',
  };
}
