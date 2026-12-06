// The marks beside the product name in the top bar (AppShell.tsx renders them). Only the development sign-in has one,
// on a local run. A demo install shows no data label (D-51): the demo flag reaches this component and changes nothing,
// so the marks of a demo install equal those of any other install (TopBarMarks.test.ts).
import { Badge } from '../components/ui/badge';

export function TopBarMarks({ development, narrow }: { demo: boolean; development: boolean; narrow: boolean; personas: boolean }) {
  return (
    <>
      {development && (
        <Badge variant="warning" className="shrink-0 rounded-full px-2 font-medium">
          {narrow ? 'Development sign-in' : 'Development sign-in, fictional persona'}
        </Badge>
      )}
    </>
  );
}
