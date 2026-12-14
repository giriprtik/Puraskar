/** Shown before the first scan (and from "Tips" later): how to get a photo the reader can use. */
export default function ScanTips({ onStart, onCancel, cloudAsk, onCloud, onFile, compact }: {
  compact?: boolean; onStart: () => void; onCancel: () => void; cloudAsk: boolean; onCloud: (allow: boolean) => void; onFile: () => void;
}) {
  const tips: [string, string, string][] = [
    ['💡', 'Good light', 'Daylight or a bright room. Turn on the torch at night. Avoid shadows across the bill.'],
    ['⬛', 'Dark, flat surface', 'Lay the bill flat on a table that is darker than the paper, so its edges stand out.'],
    ['📐', 'Fill the frame, straight', 'Hold the phone right above the bill, edges lined up with the screen. Unfold creases.'],
    ['✋', 'Hold still', 'The camera takes the photo by itself when the bill is sharp. Keep the whole bill in view, top to total.'],
  ];
  return (
    <div className="fixed inset-0 z-50 flex flex-col overflow-y-auto bg-paper px-5 pb-[calc(20px+env(safe-area-inset-bottom))] pt-[calc(20px+env(safe-area-inset-top))] lg:static lg:z-auto lg:mt-8 lg:max-w-2xl lg:rounded-[24px] lg:border lg:border-line lg:bg-card lg:p-8">
      <div className="mx-auto w-full max-w-md flex-1 space-y-4">
        <h1 className="text-2xl font-extrabold tracking-tight">Scan a bill</h1>
        <p className="text-mut">Take a photo of a paper bill, or upload a PDF e-bill. For IRD the app needs the <b className="text-ink">bill number, seller PAN/VAT, date and total</b>. A sharp photo means less typing.</p>
        {compact ? <p className="text-sm text-mut">Good light, a darker surface, the whole bill in view. Or upload an e-bill PDF.</p> : <ul className="space-y-3">
          {tips.map(([icon, title, text]) => (
            <li key={title} className="card flex gap-3 !py-3">
              <span className="grid size-10 shrink-0 place-items-center rounded-xl bg-paper text-xl" aria-hidden>{icon}</span>
              <span className="min-w-0"><b className="block">{title}</b><span className="text-sm text-mut">{text}</span></span>
            </li>
          ))}
        </ul>}
        {cloudAsk && (
          <section className="card space-y-2 border-esewa/50">
            <b className="block">Read handwritten and Nepali bills better?</b>
            <p className="text-sm text-mut">The phone reads printed bills by itself, offline. For handwriting and hard-to-read Nepali, BillBox can send the photo to Google's AI to read it. BillBox doesn't keep it there. You can change this in Profile.</p>
            <div className="grid grid-cols-2 gap-2">
              <button className="btn btn-esewa" onClick={() => onCloud(true)}>Yes, read better</button>
              <button className="btn btn-alt" onClick={() => onCloud(false)}>Phone only</button>
            </div>
          </section>
        )}
      </div>
      <div className="mx-auto mt-4 w-full max-w-md space-y-2 lg:mx-0 lg:grid lg:max-w-none lg:grid-cols-2 lg:gap-3 lg:space-y-0">
        <button className="btn btn-acc" disabled={cloudAsk} onClick={onStart}>Open the camera</button>
        <button className="btn btn-alt" disabled={cloudAsk} onClick={onFile}>Upload a PDF or photo</button>
        <button className="w-full py-2 text-sm font-bold text-mut lg:col-span-2" onClick={onCancel}>Cancel</button>
      </div>
    </div>
  );
}
