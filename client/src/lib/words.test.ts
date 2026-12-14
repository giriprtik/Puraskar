import { describe, expect, it } from 'vitest';
import { intToWords, rupeesInWords } from './words';

describe('amount in words (Nepali grouping)', () => {
  it('handles lakh and crore', () => {
    expect(intToWords(133334)).toBe('One Lakh Thirty Three Thousand Three Hundred Thirty Four');
    expect(intToWords(10000000)).toBe('One Crore');
    expect(intToWords(25075000)).toBe('Two Crore Fifty Lakh Seventy Five Thousand');
  });
  it('handles small numbers', () => {
    expect(intToWords(0)).toBe('Zero');
    expect(intToWords(19)).toBe('Nineteen');
    expect(intToWords(101)).toBe('One Hundred One');
  });
  it('adds paisa', () => {
    expect(rupeesInWords(1170)).toBe('Rupees One Thousand One Hundred Seventy Only');
    expect(rupeesInWords(1412.5)).toBe('Rupees One Thousand Four Hundred Twelve and Fifty Paisa Only');
  });
});
