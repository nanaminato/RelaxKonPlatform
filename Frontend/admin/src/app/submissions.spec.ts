import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { Submissions } from './submissions';

const row = {
  key:'old', author:'alice', revision:1, snapshot:'abc',
  request:{kind:'app',id:'alice.notes',version:'1.0.0',commit:'a'.repeat(40),project:'Notes.csproj',
    license:'MIT',permissions:'无',notes:'首次',rids:[],consent:true},
  report:{time:'2027-01-01',policy:'mock-local-v1',verdict:'建议人工复核',findings:[
    {path:'Notes.csproj',line:3,message:'外部进程调用'}]},
  files:[], changes:[], decision:{action:'return',comment:'移除外部进程',time:'2027-01-02',reviewer:'reviewer'}
};

describe('社区投稿', () => {
  it('keeps the revision chain and asks the author to confirm new inputs', async () => {
    const fixture = TestBed.createComponent(Submissions);
    const api = vi.fn().mockResolvedValue({projects:[{id:'alice.notes',kind:'app'}],records:[row]});
    fixture.componentRef.setInput('api',api);
    fixture.componentRef.setInput('developer',true);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const view = fixture.nativeElement as HTMLElement;
    expect(view.textContent).toContain('移除外部进程');
    expect(view.textContent).not.toContain('审核通过');
    view.querySelector<HTMLButtonElement>('section:last-child .primary')!.click();
    fixture.detectChanges();
    const s = fixture.componentInstance;
    expect(s.form.previous).toBe('old');
    expect(s.form.consent).toBe(false);
    expect(s.form.commit).toBe('');
    expect(s.form.version).toBe('1.0.0');
    s.form.commit = 'b'.repeat(40);
    s.form.notes = '已修改';
    s.form.consent = true;
    api.mockResolvedValueOnce({key:'new'});
    await s.save();
    expect(api).toHaveBeenCalledWith('/submissions',expect.objectContaining({previous:'old',notes:'已修改'}));
  });

  it('renders evidence and sends the current snapshot with the review', async () => {
    const fixture = TestBed.createComponent(Submissions);
    const next = {...row,revision:2,key:'new',snapshot:'def',decision:null,request:{...row.request,previous:'old'}};
    const api = vi.fn().mockResolvedValue({projects:[],records:[next,row]});
    fixture.componentRef.setInput('api',api);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const view = fixture.nativeElement as HTMLElement;
    expect(view.textContent).toContain('待复审');
    expect(view.textContent).toContain('外部进程调用');
    expect(view.textContent).not.toContain('新建投稿');
    const s = fixture.componentInstance;
    s.comment = '已确认';
    api.mockResolvedValueOnce({key:'new'});
    await s.save('approve');
    expect(api).toHaveBeenCalledWith('/submissions/new/decision',{action:'approve',comment:'已确认',snapshot:'def'});
    s.select('old');
    expect(s.canRevise).toBe(false);
  });
});
