import { CommonModule } from '@angular/common';
import { AfterViewChecked, ChangeDetectorRef, Component, ElementRef, NgZone, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Icon } from './icon';
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';

interface PublisherPaths { relaxKonOSPath: string; relaxKonServerPath: string; contentOutputPath: string; }
interface HistoryRow { relativePath: string; fileName: string; size: number; version?: string; runtime?: string; packageKind?: string; copyToOutput: boolean; isDownloadable: boolean; }
interface ExistingPackage { relativePath: string; fileName: string; size: number; version?: string; runtime?: string; packageKind?: string; isDownloadable: boolean; }
interface OutputChange { relativePath: string; action: string; reason: string; }
interface PreflightCheck { name: string; passed: boolean; detail: string; }
interface DownloadChange { action: string; fileName: string; detail: string; }
interface JobLogEntry { timestamp: string; level: string; message: string; }
interface PublisherPreview { paths: PublisherPaths; gitRoot?: string; head?: string; gitStatus?: string; presets: string[]; existingPackages: ExistingPackage[]; changes: OutputChange[]; warnings: string[]; preflightChecks: PreflightCheck[]; }
interface PublisherJob { id: string; state: string; step: string; error?: string; affectedFiles: string[]; progressCurrent: number; progressTotal: number; cancellationRequested: boolean; downloadChanges: DownloadChange[]; logs: JobLogEntry[]; }
interface ModuleSelection { moduleId: string; rids: string[]; }
interface PublisherModule extends ModuleSelection { name: string; }
interface PublisherPlan { paths: PublisherPaths; version: string; runtimes: string[]; clientRuntimes: string[]; serverRuntimes: string[]; buildClient: boolean; buildServer: boolean; includeChecksums: boolean; includeDescriptors: boolean; importAndroidApk: boolean; importAndroidAab: boolean; onlyLatestDownloadable: boolean; modules: ModuleSelection[]; historicalPackages: { relativePath: string; copyToOutput: boolean; isDownloadable: boolean }[]; }
type ChangeFilter = 'all' | '新增' | '替换' | '复制' | '隐藏';
type LogFilter = 'all' | 'warning' | 'error';
type ReleaseTab = 'version' | 'module';
interface ReleaseDraft {
  version: string;
  output: string;
  preview?: PublisherPreview;
  stale: boolean;
  previewAt: string;
  revision: number;
}
interface StepView { id: string; no: string; title: string; hint: string; done: boolean; active: boolean; failed: boolean; }

@Component({ imports: [CommonModule, FormsModule, Icon], selector: 'app-root', styleUrl: './app.css', templateUrl: './app.html' })
export class App implements OnInit, OnDestroy, AfterViewChecked {
  private readonly api = 'http://127.0.0.1:5112/api/publisher';
  private readonly hubUrl = 'http://127.0.0.1:5112/hubs/publisher';
  private hub?: HubConnection;
  private previewTimeout?: number;
  private detachScroll?: () => void;
  private discoveryRequest = 0;
  private previewRevision = 0;
  private readonly drafts: Record<ReleaseTab, ReleaseDraft> = {
    version: { version: '', output: '', stale: false, previewAt: '', revision: 0 },
    module: { version: '', output: '', stale: false, previewAt: '', revision: 0 },
  };
  private scrollLogsPending = false;
  private readonly stepMeta = [
    { id: 'paths', no: '01', title: '配置路径' },
    { id: 'plan', no: '02', title: '选择内容' },
    { id: 'preview', no: '03', title: '检查差异' },
    { id: 'logs', no: '04', title: '查看执行' },
  ];
  private readonly logLevels: Record<string, number> = { error: 3, warning: 2, success: 1, info: 0 };

  @ViewChild('logList') private logList?: ElementRef<HTMLOListElement>;
  @ViewChild('confirmDialog') private confirmDialog?: ElementRef<HTMLDialogElement>;

  readonly clientRuntimes = ['win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64'];
  readonly serverRuntimes = ['win-x64', 'win-arm64', 'linux-x64', 'linux-arm64'];
  paths: PublisherPaths = { relaxKonOSPath: '', relaxKonServerPath: '', contentOutputPath: '' };
  activeTab: ReleaseTab = 'version';
  jobTab: ReleaseTab = 'version';
  selectedClientRuntimes = ['win-x64']; selectedServerRuntimes = ['win-x64']; buildClient = true; buildServer = true; includeChecksums = true; includeDescriptors = true; importAndroidApk = false; importAndroidAab = false; onlyLatestDownloadable = false;
  histories: HistoryRow[] = []; job?: PublisherJob;
  modules: PublisherModule[] = [];
  moduleSelections: ModuleSelection[] = [];
  discoveringModules = false;
  moduleDiscoveryError = '';
  busy = false; message = '正在读取本机发布者设置…'; error = ''; realtimeConnected = false; noticeTone: 'info' | 'ok' | 'warn' = 'info';
  liveLogs: JobLogEntry[] = []; previewInProgress = false;
  activeStep = 'paths'; historyQuery = ''; changeQuery = ''; changeFilter: ChangeFilter = 'all'; logFilter: LogFilter = 'all'; autoFollowLogs = true; pendingReplacements = 0;

  constructor(private readonly zone: NgZone, private readonly changeDetector: ChangeDetectorRef) { }

  get isModuleRelease(): boolean { return this.activeTab === 'module'; }
  private get draft(): ReleaseDraft { return this.drafts[this.activeTab]; }
  get version(): string { return this.draft.version; }
  set version(value: string) { this.draft.version = value; }
  get outputPath(): string { return this.draft.output; }
  set outputPath(value: string) { this.draft.output = value; }
  get preview(): PublisherPreview | undefined { return this.draft.preview; }
  get previewStale(): boolean { return this.draft.stale; }
  get previewAt(): string { return this.draft.previewAt; }
  get outputMatchesOtherTab(): boolean {
    const output = this.normalizePath(this.outputPath);
    return !!output && output === this.normalizePath(this.drafts[this.isModuleRelease ? 'version' : 'module'].output);
  }

  selectReleaseTab(tab: ReleaseTab): void {
    if (this.busy || this.activeTab === tab) return;
    this.activeTab = tab;
    this.error = '';
    this.changeFilter = 'all';
    this.changeQuery = '';
    if (this.jobIsActive) return;
    this.noticeTone = 'info';
    this.message = this.actionStateHint;
  }

  onTabKey(event: KeyboardEvent): void {
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key) || this.busy) return;
    event.preventDefault();
    const next = event.key === 'Home' ? 'version' : event.key === 'End' ? 'module' : this.isModuleRelease ? 'version' : 'module';
    this.selectReleaseTab(next);
    document.getElementById('release-tab-' + next)?.focus();
  }

  get progressPercent(): number { return this.job?.progressTotal ? Math.round(this.job.progressCurrent / this.job.progressTotal * 100) : 0; }
  get jobIsActive(): boolean { return this.job !== undefined && ['queued', 'running'].includes(this.job.state); }
  get pathsConfigured(): boolean { return [this.paths.relaxKonOSPath, this.paths.relaxKonServerPath, this.outputPath].every(value => value.trim().length > 0); }
  get outputOverlapsSource(): boolean {
    const source = this.normalizePath(this.paths.relaxKonServerPath);
    const output = this.normalizePath(this.outputPath);
    if (!source || !output) return false;
    return output === `${source}/content` || output.startsWith(`${source}/content/`);
  }
  get versionValid(): boolean {
    const version = this.version.trim();
    return this.isModuleRelease
      ? /^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$/.test(version)
        && version.split('.').every(part => Number(part) <= 2147483647)
      : /^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$/.test(version);
  }
  get moduleTargetCount(): number { return this.moduleSelections.reduce((total, module) => total + module.rids.length, 0); }
  get targetCount(): number { return this.isModuleRelease ? this.moduleTargetCount : (this.buildClient ? this.selectedClientRuntimes.length : 0) + (this.buildServer ? this.selectedServerRuntimes.length : 0); }
  get outputCount(): number { return this.isModuleRelease ? this.moduleTargetCount : [this.buildClient, this.buildServer, this.importAndroidApk, this.importAndroidAab].filter(Boolean).length; }
  get planValid(): boolean {
    if (!this.versionValid) return false;
    if (this.isModuleRelease) return this.moduleTargetCount > 0;
    if (this.buildClient && !this.selectedClientRuntimes.length) return false;
    if (this.buildServer && !this.selectedServerRuntimes.length) return false;
    return this.outputCount > 0;
  }
  get canPreview(): boolean { return !this.busy && !this.jobIsActive; }
  get canGenerate(): boolean { return !this.busy && !this.jobIsActive && !!this.preview && !this.previewStale; }
  get presets(): string[] {
    return this.isModuleRelease ? ['Release · 框架依赖'] : this.preview?.presets?.length ? this.preview.presets : ['Release · 自包含'];
  }
  get failedChecks(): number { return this.preview?.preflightChecks.filter(check => !check.passed).length ?? 0; }
  get passedChecks(): number { return this.preview?.preflightChecks.filter(check => check.passed).length ?? 0; }
  get orderedChecks(): PreflightCheck[] {
    return [...(this.preview?.preflightChecks ?? [])].sort((left, right) => Number(left.passed) - Number(right.passed));
  }
  get changeFilters(): { value: ChangeFilter; label: string; count: number }[] {
    const changes = this.preview?.changes ?? [];
    const count = (action: ChangeFilter) => changes.filter(change => change.action === action).length;
    return [
      { value: 'all', label: '全部', count: changes.length },
      { value: '新增', label: '新增', count: count('新增') },
      { value: '替换', label: '替换', count: count('替换') },
      { value: '复制', label: '复制', count: count('复制') },
      { value: '隐藏', label: '隐藏', count: count('隐藏') },
    ];
  }
  get filteredChanges(): OutputChange[] {
    const query = this.changeQuery.trim().toLowerCase();
    return (this.preview?.changes ?? []).filter(change =>
      (this.changeFilter === 'all' || change.action === this.changeFilter)
      && (!query || change.relativePath.toLowerCase().includes(query) || change.reason.toLowerCase().includes(query)));
  }
  get copiedCount(): number { return this.histories.filter(history => history.copyToOutput).length; }
  get downloadableCount(): number { return this.histories.filter(history => history.copyToOutput && history.isDownloadable).length; }
  get filteredHistories(): HistoryRow[] {
    const query = this.historyQuery.trim().toLowerCase();
    return query ? this.histories.filter(history => history.relativePath.toLowerCase().includes(query)) : this.histories;
  }
  get filteredLogs(): JobLogEntry[] {
    const threshold = this.logFilter === 'all' ? 0 : this.logLevels[this.logFilter];
    return this.liveLogs.filter(entry => (this.logLevels[entry.level] ?? 0) >= threshold);
  }
  get steps(): StepView[] {
    return this.stepMeta.map(step => ({ ...step, hint: this.stepHint(step.id), done: this.stepDone(step.id), active: this.activeStep === step.id, failed: step.id === 'logs' && this.job?.state === 'failed' }));
  }
  get actionStateLabel(): string {
    if (this.jobIsActive) return '任务执行中';
    if (!this.preview) return '尚未检查';
    if (this.previewStale) return '计划已修改';
    return this.failedChecks ? '检查未通过' : '检查通过';
  }
  get actionStateTone(): string {
    if (this.jobIsActive) return 'warn';
    if (!this.preview || this.previewStale) return this.previewStale ? 'warn' : '';
    return this.failedChecks ? 'danger' : 'ok';
  }
  get actionStateHint(): string {
    if (this.jobIsActive) return '请等待任务结束，或取消后再调整计划。';
    if (!this.preview) return '先运行检查，确认差异后再生成。';
    if (this.previewStale) return '参数已变更，下面的差异可能已过期；请重新检查。';
    if (this.failedChecks) return `${this.failedChecks} 项检查未通过，仍可生成，但请先确认原因。`;
    return '检查结果与当前计划一致，可以生成到独立输出目录。';
  }

  runtimeName(runtime: string): string {
    const platform = runtime.startsWith('win') ? 'Windows' : runtime.startsWith('linux') ? 'Linux' : 'macOS';
    return `${platform} · ${runtime.endsWith('arm64') ? 'ARM64' : 'x64'}`;
  }
  runtimeIcon(runtime: string): string { return runtime.startsWith('win') ? 'windows' : runtime.startsWith('linux') ? 'linux' : 'apple'; }
  jobStateName(state: string): string {
    return ({ queued: '排队中', running: '正在生成', succeeded: '生成成功', failed: '生成失败', cancelled: '已取消' } as Record<string, string>)[state] || state;
  }
  dirOf(path: string): string { const index = path.lastIndexOf('/'); return index < 0 ? '' : path.slice(0, index + 1); }
  fileOf(path: string): string { const index = path.lastIndexOf('/'); return index < 0 ? path : path.slice(index + 1); }
  actionTone(action: string): string {
    return ({ 新增: 'add', 替换: 'replace', 复制: 'copy', 隐藏: 'hide' } as Record<string, string>)[action] ?? 'other';
  }
  downloadTone(action: string): string {
    return ({ 新增: 'add', 更新: 'replace', 替换: 'replace', 移除: 'hide' } as Record<string, string>)[action] ?? 'other';
  }
  formatBytes(size: number): string {
    if (!size) return '—';
    const units = ['B', 'KB', 'MB', 'GB'];
    let value = size; let unit = 0;
    while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit += 1; }
    return `${value.toFixed(unit === 0 || value >= 10 ? 0 : 1)} ${units[unit]}`;
  }

  async ngOnInit(): Promise<void> {
    // Reading the saved paths must not depend on the realtime hub: a failed SignalR handshake
    // is recoverable, an empty form is not.
    try {
      const defaults = await this.request<PublisherPaths>('/settings');
      this.loadPaths(defaults);
      void this.discoverModules();
      this.message = '请选择一个或多个目标平台，然后预览输出差异和构建前检查。';
    } catch (error) { this.error = this.errorText(error); }
    finally {
      this.detachScroll = this.listenForScroll();
      this.requestViewRefresh();
    }
    try { await this.connectRealtime(); this.requestViewRefresh(); } catch { this.realtimeConnected = false; }
  }

  ngAfterViewChecked(): void {
    if (!this.scrollLogsPending) return;
    this.scrollLogsPending = false;
    const list = this.logList?.nativeElement;
    if (list) list.scrollTop = list.scrollHeight;
  }

  ngOnDestroy(): void {
    if (this.previewTimeout) window.clearTimeout(this.previewTimeout);
    this.detachScroll?.();
    void this.hub?.stop();
  }

  isClientRuntimeSelected(runtime: string): boolean { return this.selectedClientRuntimes.includes(runtime); }
  isServerRuntimeSelected(runtime: string): boolean { return this.selectedServerRuntimes.includes(runtime); }

  onModuleSourceChange(): void {
    this.onSharedPathChange();
    this.discoveryRequest++;
    this.modules = [];
    this.moduleSelections = [];
    this.discoveringModules = false;
    this.moduleDiscoveryError = '';
  }

  async discoverModules(): Promise<void> {
    const path = this.paths.relaxKonOSPath.trim();
    if (!path) return;
    const requestId = ++this.discoveryRequest;
    this.discoveringModules = true;
    this.moduleDiscoveryError = '';
    try {
      const modules = await this.request<PublisherModule[]>('/modules', { relaxKonOSPath: path });
      if (requestId !== this.discoveryRequest) return;
      this.modules = modules;
      const previous = JSON.stringify(this.moduleSelections);
      this.moduleSelections = this.moduleSelections.flatMap(selection => {
        const supported = modules.find(module => module.moduleId === selection.moduleId)?.rids ?? [];
        const rids = selection.rids.filter(rid => supported.includes(rid));
        return rids.length ? [{ moduleId: selection.moduleId, rids }] : [];
      });
      if (JSON.stringify(this.moduleSelections) !== previous) this.markDirty('module');
    } catch (error) {
      if (requestId === this.discoveryRequest) this.moduleDiscoveryError = this.errorText(error);
    } finally {
      if (requestId === this.discoveryRequest) this.discoveringModules = false;
      this.requestViewRefresh();
    }
  }

  moduleRids(moduleId: string): string[] {
    return this.moduleSelections.find(selection => selection.moduleId === moduleId)?.rids ?? [];
  }

  selectModule(module: PublisherModule, checked: boolean): void {
    this.setModuleRids(module.moduleId, checked ? [...module.rids] : []);
  }

  toggleModuleRid(moduleId: string, rid: string, checked: boolean): void {
    const current = this.moduleRids(moduleId);
    this.setModuleRids(moduleId, checked ? [...current, rid] : current.filter(item => item !== rid));
  }

  private setModuleRids(moduleId: string, rids: string[]): void {
    this.moduleSelections = this.moduleSelections.filter(selection => selection.moduleId !== moduleId);
    if (rids.length) this.moduleSelections.push({ moduleId, rids });
    this.markDirty();
  }

  toggleClientRuntime(runtime: string, checked: boolean): void {
    this.selectedClientRuntimes = checked ? [...this.selectedClientRuntimes, runtime] : this.selectedClientRuntimes.filter(item => item !== runtime);
    this.markDirty();
  }

  toggleServerRuntime(runtime: string, checked: boolean): void {
    this.selectedServerRuntimes = checked ? [...this.selectedServerRuntimes, runtime] : this.selectedServerRuntimes.filter(item => item !== runtime);
    this.markDirty();
  }

  selectAllClient(): void { this.selectedClientRuntimes = [...this.clientRuntimes]; this.markDirty(); }
  clearClient(): void { this.selectedClientRuntimes = []; this.markDirty(); }
  selectAllServer(): void { this.selectedServerRuntimes = [...this.serverRuntimes]; this.markDirty(); }
  clearServer(): void { this.selectedServerRuntimes = []; this.markDirty(); }

  onHistoryCopy(history: HistoryRow, checked: boolean): void {
    history.copyToOutput = checked;
    if (!checked) history.isDownloadable = false;
    this.markDirty();
  }

  onHistoryDownload(history: HistoryRow, checked: boolean): void {
    history.isDownloadable = checked;
    this.markDirty();
  }

  selectAllHistory(): void {
    for (const history of this.filteredHistories) history.copyToOutput = true;
    this.markDirty();
  }

  clearHistorySelection(): void {
    for (const history of this.histories) { history.copyToOutput = false; history.isDownloadable = false; }
    this.markDirty();
  }

  dismissError(): void { this.error = ''; this.noticeTone = 'info'; this.message = '请输入版本并选择目标平台，然后重新检查。'; }

  async retryConnection(): Promise<void> {
    this.busy = true; this.error = ''; this.message = '正在重新连接本机发布服务…'; this.requestViewRefresh();
    try {
      const defaults = await this.request<PublisherPaths>('/settings');
      this.loadPaths(defaults);
      this.onModuleSourceChange();
      void this.discoverModules();
      await this.connectRealtime();
      this.noticeTone = 'ok';
      this.message = '已连接本机发布服务，可以开始检查发布计划。';
    } catch (error) { this.error = this.errorText(error); }
    finally { this.busy = false; this.requestViewRefresh(); }
  }

  goToStep(id: string, event: Event): void {
    event.preventDefault();
    const behavior: ScrollBehavior = window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth';
    document.getElementById(id)?.scrollIntoView({ behavior, block: 'start' });
  }

  onSharedPathChange(): void {
    this.markDirty('version');
    this.markDirty('module');
  }

  markDirty(tab = this.activeTab): void {
    const draft = this.drafts[tab];
    draft.revision++;
    if (draft.stale) return;
    draft.stale = !!draft.preview;
    if (tab !== this.activeTab || !draft.preview) return;
    this.noticeTone = 'warn';
    this.message = '发布计划已修改；请重新检查后再生成。';
  }

  async previewPlan(): Promise<boolean> {
    if (!this.validatePlan()) return false;
    this.previewRevision = this.draft.revision;
    this.busy = true; this.previewInProgress = true; this.error = ''; this.liveLogs = []; this.message = '正在执行只读构建前检查并扫描旧发布数据…'; this.noticeTone = 'info';
    this.requestViewRefresh();
    try {
      this.savePaths();
      await this.connectRealtime();
      this.previewTimeout = window.setTimeout(() => this.finishPreviewFailure('预览在 15 秒内未收到完成事件。请检查 SignalR 连接和后端日志。'), 15_000);
      await this.hub!.send('StartPreview', this.plan());
      return true;
    } catch (error) { this.finishPreviewFailure(this.errorText(error)); return false; }
  }

  generate(): void {
    if (!this.validatePlan()) return;
    if (!this.preview) { void this.previewPlan(); return; }
    if (this.previewStale) { this.error = '发布计划已修改，请先重新检查后再生成。'; return; }
    const replacements = this.preview.changes.filter(change => change.action === '替换').length;
    this.pendingReplacements = replacements;
    if (replacements && this.confirmDialog) { this.confirmDialog.nativeElement.showModal(); return; }
    void this.startGeneration();
  }

  async startGeneration(): Promise<void> {
    if (!this.validatePlan() || this.previewStale || this.jobIsActive) return;
    const plan = this.plan();
    this.jobTab = this.activeTab;
    this.busy = true; this.error = ''; this.noticeTone = 'info';
    try {
      await this.connectRealtime();
      this.liveLogs = [];
      this.job = await this.request<PublisherJob>('/generate', plan);
      this.scrollLogsPending = true;
      await this.hub!.invoke('Subscribe', this.job.id);
      this.message = '发布任务已开始；状态与执行日志将通过 SignalR 实时更新。';
    } catch (error) { this.error = this.errorText(error); } finally { this.busy = false; this.requestViewRefresh(); }
  }

  async cancel(): Promise<void> {
    if (!this.job || !['queued', 'running'].includes(this.job.state)) return;
    try {
      this.job = await this.request<PublisherJob>(`/jobs/${this.job.id}/cancel`, {});
      this.applyJobUpdate(this.job);
      this.message = '已请求取消，正在安全停止当前构建。';
      this.noticeTone = 'warn';
    } catch (error) { this.error = this.errorText(error); } finally { this.requestViewRefresh(); }
  }

  onLogScroll(event: Event): void {
    const element = event.target as HTMLElement;
    const atBottom = element.scrollHeight - element.scrollTop - element.clientHeight < 48;
    if (atBottom === this.autoFollowLogs) return;
    this.autoFollowLogs = atBottom;
    this.requestViewRefresh();
  }

  jumpToLatest(): void {
    this.autoFollowLogs = true;
    this.scrollLogsPending = true;
    this.requestViewRefresh();
  }

  toggleAutoFollow(checked: boolean): void {
    this.autoFollowLogs = checked;
    if (checked) this.scrollLogsPending = true;
    this.requestViewRefresh();
  }

  selectLogFilter(filter: LogFilter): void {
    this.logFilter = filter;
    if (this.autoFollowLogs) this.scrollLogsPending = true;
  }

  private plan(): PublisherPlan {
    const module = this.isModuleRelease;
    const runtimes = [...new Set([...this.selectedClientRuntimes, ...this.selectedServerRuntimes])];
    return {
      paths: { ...this.paths, contentOutputPath: this.outputPath.trim() }, version: this.version.trim(),
      runtimes: module ? [] : runtimes, clientRuntimes: module ? [] : this.selectedClientRuntimes, serverRuntimes: module ? [] : this.selectedServerRuntimes,
      buildClient: !module && this.buildClient, buildServer: !module && this.buildServer,
      includeChecksums: !module && this.includeChecksums, includeDescriptors: !module && this.includeDescriptors,
      importAndroidApk: !module && this.importAndroidApk, importAndroidAab: !module && this.importAndroidAab, onlyLatestDownloadable: !module && this.onlyLatestDownloadable,
      modules: module ? this.moduleSelections : [],
      historicalPackages: module ? [] : this.histories.map(history => ({ relativePath: history.relativePath, copyToOutput: history.copyToOutput, isDownloadable: history.isDownloadable })),
    };
  }

  private validatePlan(): boolean {
    if (!this.pathsConfigured) { this.error = '请先填写三个本机绝对路径。'; return false; }
    if (this.outputOverlapsSource) { this.error = '独立输出目录不能位于 RelaxKonServer 的 Content 内。'; return false; }
    if (this.outputMatchesOtherTab) { this.error = '请为版本发布和模块发布填写不同的输出目录。'; return false; }
    const version = this.version.trim();
    if (!version) { this.error = '请输入版本号，例如 0.1.2。'; return false; }
    if (!this.versionValid) { this.error = this.isModuleRelease ? '模块版本必须为三段数字（例如 1.2.3）。' : '版本号只能包含字母、数字、点、下划线和连字符。'; return false; }
    if (this.isModuleRelease) {
      if (this.moduleTargetCount) return true;
      this.error = '至少选择一个模块目标平台。';
      return false;
    }
    if (this.buildClient && !this.selectedClientRuntimes.length) { this.error = '至少选择一个客户端目标平台。'; return false; }
    if (this.buildServer && !this.selectedServerRuntimes.length) { this.error = '至少选择一个服务端目标平台。'; return false; }
    if (!this.planValid) {
      this.error = '至少选择客户端 ZIP、服务端 ZIP 或 Android 导入中的一项。';
      return false;
    }
    return true;
  }

  private loadPaths(defaults: PublisherPaths): void {
    const saved = localStorage.getItem('relaxkon.publisher.paths');
    const paths = saved ? JSON.parse(saved) as Partial<PublisherPaths> & { moduleOutputPath?: string } : {};
    this.paths = { ...defaults, ...paths };
    this.drafts.version.output = paths.contentOutputPath ?? defaults.contentOutputPath;
    this.drafts.module.output = paths.moduleOutputPath ?? (defaults.contentOutputPath ? defaults.contentOutputPath.replace(/[\\/]+$/, '') + '-modules' : '');
    this.onSharedPathChange();
  }

  private savePaths(): void {
    localStorage.setItem('relaxkon.publisher.paths', JSON.stringify({
      ...this.paths, contentOutputPath: this.drafts.version.output, moduleOutputPath: this.drafts.module.output,
    }));
  }

  private async connectRealtime(): Promise<void> {
    if (!this.hub) {
      this.hub = new HubConnectionBuilder()
        .withUrl(this.hubUrl)
        .withAutomaticReconnect()
        .configureLogging(LogLevel.Warning)
        .build();
      // SignalR invokes handlers outside Angular's render scheduler.  NgZone.run alone is
      // a no-op for rendering when this application runs zoneless, so every external
      // notification must explicitly mark the view dirty.
      this.hub.on('jobUpdated', (job: PublisherJob) => this.applyRealtimeUpdate(() => this.applyJobUpdate(job)));
      this.hub.on('previewLog', (entry: JobLogEntry) => this.applyRealtimeUpdate(() => this.appendLiveLog(entry.level, entry.message, entry.timestamp)));
      this.hub.on('previewCompleted', (preview: PublisherPreview) => this.applyRealtimeUpdate(() => this.finishPreview(preview)));
      this.hub.on('previewFailed', (message: string) => this.applyRealtimeUpdate(() => this.finishPreviewFailure(message)));
      this.hub.onclose(() => this.applyRealtimeUpdate(() => {
        this.realtimeConnected = false;
        if (this.jobIsActive) this.error = '与本机发布服务的实时连接已断开；任务状态无法继续自动更新。';
      }));
      this.hub.onreconnected(async () => {
        this.applyRealtimeUpdate(() => { this.realtimeConnected = true; this.error = ''; });
        const activeJob = this.job;
        if (activeJob && ['queued', 'running'].includes(activeJob.state)) await this.hub?.invoke('Subscribe', activeJob.id);
      });
    }
    if (this.hub.state === HubConnectionState.Connected) { this.realtimeConnected = true; return; }
    if (this.hub.state === HubConnectionState.Disconnected) await this.hub.start();
    else throw new Error('本机发布服务的 SignalR 实时连接正在重连，请稍后重试。');
    this.realtimeConnected = true;
  }

  private applyJobUpdate(job: PublisherJob): void {
    this.job = job;
    this.liveLogs = job.logs ?? [];
    this.scrollLogsPending = this.autoFollowLogs;
    this.message = job.step;
    this.noticeTone = job.state === 'succeeded' ? 'ok' : job.state === 'cancelled' ? 'warn' : 'info';
    if (job.state === 'failed') this.error = job.error ?? '发布任务失败。';
    if (job.state === 'cancelled') this.message = '任务已取消；独立输出保持不变。';
  }

  private appendLiveLog(level: string, message: string, timestamp = new Date().toISOString()): void {
    this.liveLogs = [...this.liveLogs, { timestamp, level, message }].slice(-1_000);
    if (this.autoFollowLogs) this.scrollLogsPending = true;
  }

  private applyRealtimeUpdate(update: () => void): void {
    this.zone.run(() => {
      update();
      this.requestViewRefresh();
    });
  }

  private requestViewRefresh(): void { this.changeDetector.markForCheck(); }

  private finishPreview(preview: PublisherPreview): void {
    if (!this.previewInProgress) return;
    if (this.previewTimeout) window.clearTimeout(this.previewTimeout);
    this.previewTimeout = undefined;
    const previous = new Map(this.histories.map(history => [history.relativePath, history]));
    this.draft.preview = preview;
    this.draft.stale = this.previewRevision !== this.draft.revision;
    this.draft.previewAt = new Date().toLocaleString('zh-CN', { hour12: false });
    if (!this.isModuleRelease && !this.draft.stale) this.histories = preview.existingPackages
      .filter(item => /\.(zip|apk|aab)$/i.test(item.relativePath))
      .map(item => {
        const old = previous.get(item.relativePath);
        return {
          ...item,
          copyToOutput: old?.copyToOutput ?? false,
          isDownloadable: item.isDownloadable ? (old?.isDownloadable ?? true) : false,
        };
      });
    this.message = this.draft.stale ? '发布计划已修改，请重新检查。' : '检查完成，预览可用于生成。';
    this.noticeTone = this.draft.stale ? 'warn' : 'ok';
    this.busy = false;
    this.previewInProgress = false;
  }

  private finishPreviewFailure(message: string): void {
    if (this.previewTimeout) window.clearTimeout(this.previewTimeout);
    this.previewTimeout = undefined;
    this.error = message;
    this.appendLiveLog('error', message);
    this.busy = false;
    this.previewInProgress = false;
  }

  private async request<T>(path: string, body?: unknown): Promise<T> {
    const controller = new AbortController();
    const timeoutMilliseconds = 15_000;
    const timeout = window.setTimeout(() => controller.abort(), timeoutMilliseconds);
    try {
      const response = await fetch(`${this.api}${path}`, body === undefined
        ? { signal: controller.signal }
        : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal: controller.signal });
      const payload = await response.json() as T & { error?: string };
      if (!response.ok) throw new Error(payload.error ?? `请求失败（${response.status}）`);
      return payload;
    } catch (error) {
      if (controller.signal.aborted) throw new Error(`本机发布 API 在 ${timeoutMilliseconds / 1000} 秒内没有响应。请确认服务正在运行，然后重试。`);
      throw error;
    } finally { window.clearTimeout(timeout); }
  }

  private listenForScroll(): () => void {
    let queued = false;
    const update = () => {
      queued = false;
      let current = this.stepMeta[0].id;
      for (const step of this.stepMeta) {
        const element = document.getElementById(step.id);
        if (element && element.getBoundingClientRect().top <= 180) current = step.id;
      }
      if (current !== this.activeStep) { this.activeStep = current; this.requestViewRefresh(); }
    };
    const handler = () => {
      if (queued) return;
      queued = true;
      window.requestAnimationFrame(update);
    };
    window.addEventListener('scroll', handler, { passive: true });
    return () => window.removeEventListener('scroll', handler);
  }

  private normalizePath(path: string): string {
    return path.trim().replace(/\\/g, '/').replace(/\/+$/, '').toLowerCase();
  }

  private stepDone(id: string): boolean {
    if (id === 'paths') return this.pathsConfigured && !this.outputOverlapsSource;
    if (id === 'plan') return this.planValid;
    if (id === 'preview') return !!this.preview && !this.previewStale && this.failedChecks === 0;
    return this.job?.state === 'succeeded';
  }

  private stepHint(id: string): string {
    if (id === 'paths') {
      const filled = [this.paths.relaxKonOSPath, this.paths.relaxKonServerPath, this.outputPath].filter(value => value.trim()).length;
      return `${filled}/3 已填写`;
    }
    if (id === 'plan') return this.planValid ? `${this.targetCount} 个目标平台` : '待填写版本与目标';
    if (id === 'preview') {
      if (!this.preview) return '未检查';
      if (this.previewStale) return '需重新检查';
      return this.failedChecks ? `${this.failedChecks} 项未通过` : `${this.passedChecks} 项检查通过`;
    }
    return this.job ? this.jobStateName(this.job.state) : '未开始';
  }

  private errorText(error: unknown): string { return error instanceof Error ? error.message : '发生未知错误。'; }
}
