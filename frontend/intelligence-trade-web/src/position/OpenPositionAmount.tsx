import { MISSING_VALUE } from '../portfolio/portfolioFormatting';

export function OpenPositionAmount({ value, unit }: { value: string; unit: string | null | undefined }) {
  return <>{value}{value !== MISSING_VALUE && unit && <> <span className="open-position-unit">{unit}</span></>}</>;
}
