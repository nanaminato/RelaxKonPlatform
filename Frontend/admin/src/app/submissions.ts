import { Component, Input, OnDestroy, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';

interface Project { kind: string; id: string }
interface Proposal extends Project {
  version: string; commit: string; project: string; license: string; permissions: string;
  notes: string; rids: string[]; consent: boolean; previous?: string;
}
interface RecordRow {
  key: string; revision: number; author: string; snapshot: string; request: Proposal;
  files: {path: string; bytes: number; sha256: string}[]; changes: string[];
  report: {policy: string; time: string; verdict: string; findings: {path: string; line: number; message: string}[]};
  decision?: {action: string; comment: string; reviewer: string; time: string};
}
type Request = <T>(path: string, body?: object) => Promise<T>;
@Component({
  selector: 'app-submissions', imports: [FormsModule], templateUrl: './submissions.html',
  styleUrls: ['./app.css','./submissions.css']
})
export class Submissions implements OnInit, OnDestroy {
  @Input({required:true}) api!: Request;
  @Input() developer = false;
  readonly projects = signal<Project[]>([]);
  readonly records = signal<RecordRow[]>([]);
  readonly current = signal('');
  readonly editing = signal(false);
  readonly pending = signal(false);
  readonly error = signal('');
  readonly preview = signal('');
  readonly platforms = ['linux-x64','win-x64','linux-arm64','win-arm64'];
  form = this.blank();
  comment = '';
  filter = '';
  private timer?: number;
  private generation = 0;
  private blank(): Proposal {
    return {id:'',kind:'app',version:'',commit:'',project:'',license:'',permissions:'',notes:'',rids:[],consent:false};
  }
  ngOnInit() {
    void this.load();
    this.timer = window.setInterval(() => { if (!this.pending() && !this.editing()) void this.load(); }, 15000);
  }
  ngOnDestroy() { window.clearInterval(this.timer); }
  get selected() { return this.records().find(r => r.key === this.current()); }
  get visible() { return this.records().filter(r => !this.filter || (r.decision?.action ?? 'pending') === this.filter); }
  get canRevise() { return this.selected?.decision?.action === 'return' &&
    !this.records().some(r => r.request.previous === this.current()); }
  label(row: RecordRow) {
    switch (row.decision?.action) {
      case 'approve': return '已通过';
      case 'return': return '已退回';
      case 'reject': return '已拒绝';
      default: return row.revision > 1 ? '待复审' : '待审核';
    }
  }
  date(t: string) { return new Date(t).toLocaleString('zh-CN'); }
  async load() {
    const generation = ++this.generation;
    try {
      const data = await this.api<{projects:Project[];records:RecordRow[]}>('/submissions');
      if (generation !== this.generation) return;
      this.projects.set(data.projects);
      this.records.set(data.records);
      if (!this.selected && !this.editing()) this.current.set(this.visible[0]?.key ?? '');
    } catch (e) { this.error.set(String(e)); }
  }
  select(key: string) {
    this.current.set(key);
    this.editing.set(false);
    this.comment = '';
    this.preview.set('');
    this.error.set('');
  }
  edit(row?: RecordRow) {
    this.form = row ? {...row.request, previous:row.key, consent:false, commit:'', notes:''} :
      {...this.blank(), ...this.projects()[0]};
    this.error.set('');
    this.editing.set(true);
  }
  toggle(rid: string) {
    this.form.rids = this.form.rids.includes(rid) ? this.form.rids.filter(r => r !== rid) : [...this.form.rids,rid];
  }
  async save(action?: string) {
    if (this.pending()) return;
    const row = this.selected;
    this.pending.set(true);
    this.error.set('');
    try {
      const result = action && row ?
        await this.api<RecordRow>('/submissions/' + row.key + '/decision', {action, comment:this.comment, snapshot:row.snapshot}) :
        await this.api<RecordRow>('/submissions', this.form);
      this.filter = '';
      this.select(result.key);
      await this.load();
    } catch (e) { this.error.set(String(e)); }
    finally { this.pending.set(false); }
  }
  async view(key: string, index: number) {
    this.preview.set('');
    try {
      const result = await this.api<{text:string}>('/submissions/' + key + '/files/' + index);
      if (this.current() === key) this.preview.set(this.selected!.files[index].path + '\n' + result.text);
    } catch (e) { this.error.set(String(e)); }
  }
}
