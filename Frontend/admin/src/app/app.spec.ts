import { TestBed } from '@angular/core/testing';
import { App } from './app';
import { vi } from 'vitest';

describe('App', () => {
  beforeEach(async () => {
    vi.stubGlobal('fetch', vi.fn(async () => Response.json([
      { kind: 'app', id: 'relaxkonos.notepad', name: 'Notebook', version: '1.0.4', rids: [] },
      { kind: 'module', id: 'cloud-webdav', name: 'WebDAV', version: '', rids: ['win-x64'] }
    ])));
    await TestBed.configureTestingModule({
      imports: [App],
    })
      .compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('should render the publisher workbench', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toContain('发布工作台');
  });
  afterEach(() => vi.unstubAllGlobals());

  it('only offers application and module releases', async () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    await app.refresh();
    expect(app.ready).toBe(true);
    expect(app.version).toBe('1.0.4');
    app.tab('module');
    expect(app.ready).toBe(false);
    app.version = '1.0.0';
    expect(app.ready).toBe(true);
    app.toggle('win-x64');
    expect(app.ready).toBe(false);
    app.tab('app');
    expect(app.rids).toEqual([]);
  });

  it('keeps channel mutations hidden from viewers and shows failures and expiry', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    app.user.set({name:'ops', role:'viewer'});
    const pkg = { kind:'module', id:'webdav', version:'1.0.0', rid:'linux-x64', digest:'ab' };
    const stable = {channel:'stable', packages:[], history:[], paused:[], expiry:'2020-01-01T00:00:00Z'};
    app.dashboard.set({stable,dev:{...stable,channel:'dev',packages:[pkg]},tasks:[],automatic:true});
    app.tasks.set([{id:'1',actor:'dev-watch',state:'failed',startedAt:'2020-01-01',step:'sync',error:'构建失败'}]);
    fixture.detectChanges();
    const view = fixture.nativeElement as HTMLElement;
    expect(view.textContent).toContain('已过期');
    expect(view.textContent).toContain('构建失败');
    expect(view.textContent).not.toMatch(/审核归档|同步 Git|账号权限|续签目录/);
    app.user.set({name:'release',role:'reviewer'});
    fixture.detectChanges();
    expect(view.textContent).toContain('审核归档');
    expect(view.textContent).not.toContain('审核通过并发布');
    expect(view.textContent).not.toContain('同步 Git');
    app.user.set({name:'owner',role:'admin'});
    fixture.detectChanges();
    expect(view.textContent).toContain('账号权限');
    expect(view.textContent).toContain('续签目录');
  });

  it('groups pending platforms and excludes published digests', () => {
    const app = TestBed.createComponent(App).componentInstance;
    const pkg = {kind:'module',id:'cloud',version:'1.0.0',rid:'linux-x64',digest:'a'};
    const feed = {channel:'dev',packages:[pkg,{...pkg,rid:'win-x64'}],history:[],paused:[]};
    app.dashboard.set({dev:feed,stable:{...feed,channel:'stable',packages:[]},automatic:false,tasks:[]});
    expect(app.candidates).toHaveLength(1);
    app.dashboard.set({dev:feed,stable:{...feed,channel:'stable'},automatic:false,tasks:[]});
    expect(app.candidates).toHaveLength(0);
  });
});
