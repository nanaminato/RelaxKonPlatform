import { Submissions } from './submissions';
import { Component, OnDestroy, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';

interface Target {
  kind: 'app' | 'module';
  id: string;
  name: string;
  version: string;
  rids: string[];
}
interface Package { kind: string; id: string; version: string; rid: string; digest: string }
interface EventRow { time: string; actor: string; kind: string; action: string; snapshot: string }
interface Feed {
  channel: string; packages: Package[]; history: EventRow[]; paused: string[];
  expiry?: string; warning?: string; sequence?: number;
}
interface Summary { id: string; actor: string; step: string; state: string; startedAt: string; error?: string }
interface Dashboard { dev: Feed; stable: Feed; automatic: boolean; tasks: Summary[] }
interface User { developer?: boolean; name: string; role: string }
interface Job {
  reviewToken?: string;
  actor: string;
  id: string;
  state: string;
  step: string;
  finishedAt?: string;
  error?: string;
  logs: { message: string }[];
  affectedFiles: string[];
}

@Component({ selector: 'app-root', imports: [FormsModule, Submissions], templateUrl: './app.html', styleUrl: './app.css' })
export class App implements OnDestroy {
  private readonly api = 'http://127.0.0.1:5112/api/publisher';
  private timer?: number;
  private destroyed = false;
  readonly targets = signal<Target[]>([]);
  readonly job = signal<Job | null>(null);
  readonly error = signal('');
  readonly busy = signal(false);
  readonly loading = signal(false);
  readonly selected = signal<Target | null>(null);
  kind: Target['kind'] = 'app';
  search = '';
  version = '';
  rids: string[] = [];

  token = '';
  page = '渠道发布';
  readonly user = signal<User | null>(null);
  readonly dashboard = signal<Dashboard | null>(null);
  readonly tasks = signal<Summary[]>([]);
  readonly accounts = signal<User[]>([]);
  readonly reviewed = signal<Package | null>(null);
  readonly dismissed = signal('');
  private interval?: number;
  private checking = false;
  readonly notifications = signal(false);
  readonly supportsNotifications = 'Notification' in window;
  private lastFailure?: string;
  async toggleNotifications() {
    if (this.notifications()) { this.notifications.set(false); return; }
    const granted = await Notification.requestPermission() === 'granted';
    this.notifications.set(granted);
    if (!granted) this.error.set('未获得浏览器通知权限，失败提醒仍会显示在工作台。');
  }
  private showTasks(tasks: Summary[]) {
    this.tasks.set(tasks);
    const failed = this.failure;
    if (failed && failed.id !== this.lastFailure && this.notifications()) {
      try { new Notification('Publisher · 任务失败', { body: failed.step, tag: failed.id }); }
      catch { this.notifications.set(false); }
    }
    this.lastFailure = failed?.id;
  }
  ngOnDestroy() { this.destroyed = true; window.clearTimeout(this.timer); window.clearInterval(this.interval); }
  readonly submissionApi = this.request.bind(this);
  get developer() { return this.user()?.role === 'developer'; }
  get admin() { return this.user()?.role === 'admin'; }
  get builder() { return this.admin || this.user()?.role === 'builder'; }
  get reviewer() { return this.admin || this.user()?.role === 'reviewer'; }
  get failure() { return this.tasks().find(t => t.state === 'failed'); }
  get candidates() {
    const data = this.dashboard();
    if (!data) return [];
    const pending = data.dev.packages.filter(p => !data.stable.packages.some(s =>
      s.id === p.id && s.version === p.version && s.kind === p.kind && s.rid === p.rid && s.digest === p.digest));
    return pending.filter((p,i) => pending.findIndex(q => p.id === q.id && p.kind === q.kind && p.version === q.version) === i);
  }
  date(time?: string) { return time ? new Date(time).toLocaleString('zh-CN') : '暂无签名目录'; }
  health(f: Feed) {
    return !f.expiry ? '未发布' : Date.parse(f.expiry) <= Date.now() ? '已过期' :
      Date.parse(f.warning!) <= Date.now() ? '即将到期' : '有效';
  }
  async login() {
    try {
      this.user.set(await this.request<User>('/session'));
      this.error.set('');
      if (this.developer) this.page = '社区投稿';
      await this.update();
      this.interval = window.setInterval(() => void this.update(), 10000);
      if (this.developer) return;
      const id = sessionStorage.getItem('publisher.job');
      if (id) { this.busy.set(true); void this.poll(id); }
    } catch (e) { this.error.set(String(e)); }
  }
  logout() { sessionStorage.removeItem('publisher.job'); location.reload(); }
  async update() {
    if (this.checking) return;
    this.checking = true;
    try {
      this.user.set(await this.request<User>('/session'));
      if (this.developer) return;
      if (this.admin) this.accounts.set(await this.request<User[]>('/accounts'));
      const data = await this.request<Dashboard>('/channels');
      this.dashboard.set(data);
      this.showTasks(data.tasks);
    } catch (e) {
      this.dashboard.set(null);
      this.error.set(String(e));
      if (this.developer) return;
      try { this.showTasks(await this.request<Summary[]>('/tasks')); } catch {}
    } finally { this.checking = false; }
  }
  async setRole(name: string, role: string) {
    try { this.accounts.set(await this.request<User[]>('/accounts', {name, role})); }
    catch (e) { this.error.set(String(e)); }
  }
  async action(action: string, channel: string, kind = '', item?: Package, snapshot = '') {
    if (this.busy()) return;
    if (action === 'approve' && !confirm('确认将 ' + item?.id + ' ' + item?.version + ' 发布到 Stable？')) return;
    if (action === 'rollback' && !confirm('确认恢复 ' + channel + ' 整个 ' + kind + ' 目录？已安装设备不会降级。')) return;
    const token = this.job()?.reviewToken ?? '';
    this.reviewed.set(action === 'review' && item ? item : null);
    this.busy.set(true);
    this.job.set(null);
    this.error.set('');
    try {
      const job = await this.request<Job>('/channels', {action, channel, kind, snapshot,
        id: item?.id ?? '', version: item?.version ?? '', token});
      this.job.set(job);
      sessionStorage.setItem('publisher.job', job.id);
      void this.poll(job.id);
    } catch (e) { this.error.set(String(e)); this.busy.set(false); }
  }

  get items() {
    const query = this.search.trim().toLowerCase();
    return this.targets().filter(t => t.kind === this.kind && (t.name + ' ' + t.id).toLowerCase().includes(query));
  }
  get ready() {
    return !this.busy() && !!this.selected() && (this.kind === 'app' ||
      (this.rids.length > 0 && /^\d+\.\d+\.\d+$/.test(this.version)));
  }
  select(target: Target | null) {
    this.selected.set(target);
    this.version = target?.version ?? '';
    this.rids = [...(target?.rids ?? [])];
  }
  tab(kind: Target['kind']) {
    this.kind = kind;
    this.search = '';
    this.select(this.items[0] ?? null);
  }
  toggle(rid: string) {
    this.rids = this.rids.includes(rid) ? this.rids.filter(r => r !== rid) : [...this.rids, rid];
  }

  private async request<T>(path: string, body?: object): Promise<T> {
    const response = await fetch(this.api + path, {
      headers: { Authorization: 'Bearer ' + this.token.trim(), 'Content-Type': 'application/json' },
      method: body ? 'POST' : 'GET', body: body ? JSON.stringify(body) : undefined
    });
    if (response.status === 401) {
      if (this.user()) this.logout();
      throw new Error('访问令牌无效或账号已停用。');
    }
    if (response.status === 403) throw new Error('当前角色无权执行此操作。');
    if (!response.ok) {
      const data = await response.json().catch(() => ({}));
      throw new Error(data.error || data.title || '请求失败 ' + response.status);
    }
    return response.json();
  }
  async refresh() {
    this.loading.set(true);
    this.error.set('');
    try {
      this.targets.set(await this.request<Target[]>('/targets'));
      this.tab(this.kind);
    } catch (e) { this.error.set('无法加载项目，请检查本机发布服务和路径配置。' + e); }
    finally { this.loading.set(false); }
  }
  async publish() {
    const target = this.selected();
    if (!target || !this.ready) return;
    this.busy.set(true);
    this.error.set('');
    this.job.set(null);
    try {
      const job = await this.request<Job>('/generate', {
        kind: target.kind, id: target.id, version: this.version, rids: this.rids
      });
      this.job.set(job);
      sessionStorage.setItem('publisher.job', job.id);
      void this.poll(job.id);
    } catch (e) { this.error.set(String(e)); this.busy.set(false); }
  }
  async cancel() {
    const job = this.job();
    if (job) {
      try { await this.request('/jobs/' + job.id + '/cancel', {}); }
      catch (e) { this.error.set(String(e)); }
    }
  }
  private async poll(id: string) {
    try {
      const job = await this.request<Job>('/jobs/' + id);
      this.job.set(job);
      if (!job.finishedAt) {
        if (!this.destroyed) this.timer = window.setTimeout(() => void this.poll(id), 750);
        return;
      }
    } catch (e) { this.error.set('无法确认任务状态。' + e); }
    this.busy.set(false);
    sessionStorage.removeItem('publisher.job');
    void this.update();
  }
}
