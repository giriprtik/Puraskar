/** Bill photo capture: native camera in the app, a file input in the browser. */
import { Camera, CameraResultType, CameraSource } from '@capacitor/camera';
import { NATIVE } from './platform';

export async function takePhoto(source: 'camera' | 'library'): Promise<Blob | null> {
  if (NATIVE) {
    try {
      const p = await Camera.getPhoto({
        source: source === 'camera' ? CameraSource.Camera : CameraSource.Photos,
        resultType: CameraResultType.Uri, quality: 85, width: 2000, correctOrientation: true,
      });
      if (!p.webPath) return null;
      return await (await fetch(p.webPath)).blob();
    } catch (e) {
      if (/cancel/i.test(String((e as Error)?.message))) return null;
      throw e;
    }
  }
  return new Promise(resolve => {
    const input = document.createElement('input');
    input.type = 'file'; input.accept = source === 'camera' ? 'image/*' : 'image/*,application/pdf,.pdf';
    if (source === 'camera') input.setAttribute('capture', 'environment');
    input.onchange = () => resolve(input.files?.[0] ?? null);
    input.oncancel = () => resolve(null);
    input.click();
  });
}

/** Shrinks a photo to ≤ 2000 px JPEG before upload (phones take 4–12 MB photos). */
export async function compress(blob: Blob, max = 2000): Promise<Blob> {
  if (blob.size < 900_000) return blob;
  const bmp = await createImageBitmap(blob).catch(() => null);
  if (!bmp) return blob;
  const s = Math.min(1, max / Math.max(bmp.width, bmp.height));
  const c = document.createElement('canvas');
  c.width = Math.round(bmp.width * s); c.height = Math.round(bmp.height * s);
  c.getContext('2d')!.drawImage(bmp, 0, 0, c.width, c.height);
  return new Promise(r => c.toBlob(b => r(b ?? blob), 'image/jpeg', 0.85));
}
