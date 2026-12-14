import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, cached, post, server, signOutLocal } from '../lib/api';
import { store } from '../lib/store';
import { cloudAllowed, setCloudAllowed } from '../lib/ocr';
import type { Config, User } from '../lib/types';
import { Field, Header, useToast } from '../components/ui';

export default function Me() {
  const qc = useQueryClient(), toast = useToast();
  const me = useQuery({ queryKey: ['me'], queryFn: () => cached<User>('/api/me') });
  const [name, setName] = useState(''); const [address, setAddress] = useState('');
  const [srv, setSrv] = useState(server());
  const [busy, setBusy] = useState(false);
  const cfg = useQuery({ queryKey: ['config'], queryFn: () => cached<Config>('/api/config'), staleTime: 300_000 });
  const [cloud, setCloud] = useState(cloudAllowed());
  useEffect(() => { if (me.data) { setName(me.data.name ?? ''); setAddress(me.data.address ?? ''); } }, [me.data]);

  const save = async (e: React.FormEvent) => {
    e.preventDefault(); setBusy(true);
    try { await post('/api/me', { name: name.trim(), address: address.trim() }, 'PUT'); await qc.invalidateQueries({ queryKey: ['me'] }); toast('Profile saved'); }
    catch (x) { toast((x as Error).message); } finally { setBusy(false); }
  };
  const signOut = async () => { await post('/api/auth/logout').catch(() => null); qc.clear(); signOutLocal(); };
  const remove = async () => {
    if (!confirm('Delete your BillBox account, bills and photos? This cannot be undone.')) return;
    try { await api('/api/me', { method: 'DELETE' }); qc.clear(); signOutLocal(); } catch (x) { toast((x as Error).message); }
  };

  return (
    <>
      <Header title="Profile" />
      <div className="space-y-5 px-4 pb-6 lg:max-w-2xl">
        <form onSubmit={save} className="card space-y-3">
          <p className="text-sm text-mut">IRD's prize form asks for these. They're only used to fill it for you.</p>
          <Field label="Mobile"><input className="field mono" value={me.data?.phone ?? ''} disabled /></Field>
          <Field label="Full name"><input className="field" value={name} onChange={e => setName(e.target.value)} autoComplete="name" maxLength={80} /></Field>
          <Field label="Address"><input className="field" value={address} onChange={e => setAddress(e.target.value)} placeholder="e.g. Baluwatar-4, Kathmandu" autoComplete="street-address" maxLength={160} /></Field>
          <button className="btn" disabled={busy}>Save</button>
        </form>

        {cfg.data?.cloudOcr && (
          <label className="card flex items-start gap-3">
            <input type="checkbox" className="mt-1 size-5 shrink-0 accent-acc" checked={cloud} onChange={e => { setCloud(e.target.checked); setCloudAllowed(e.target.checked); }} />
            <span className="min-w-0"><b className="block">Cloud reading for hard bills</b>
              <span className="text-sm text-mut">For handwritten or faint bills the phone can't read, the photo is sent to Google Cloud Vision to read the text. Nothing is kept there by BillBox.</span></span>
          </label>
        )}

        <details className="card">
          <summary className="cursor-pointer font-bold">Server</summary>
          <div className="mt-3 space-y-2">
            <input className="field mono text-sm" value={srv} onChange={e => setSrv(e.target.value)} placeholder="http://192.168.1.185:5080" />
            <button className="btn btn-alt" onClick={() => { store.set('bb-server', srv.trim() || null); qc.invalidateQueries(); toast('Server updated'); }}>Use this server</button>
          </div>
        </details>

        <button className="btn btn-alt" onClick={signOut}>Sign out</button>
        <button className="w-full py-2 text-sm font-bold text-acc" onClick={remove}>Delete my account and data</button>
      </div>
    </>
  );
}
