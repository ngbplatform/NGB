import { httpGet } from '../api/http';
import type { DocumentRecord } from './types';

export type PrintCellStyle = {
  font: string;
  size: number;
  bold: boolean;
  italic: boolean;
  color: string | null;
  fill: string | null;
  alignment: 'general' | 'left' | 'center' | 'right';
  wrap: boolean;
  topBorder: boolean;
  rightBorder: boolean;
  bottomBorder: boolean;
  leftBorder: boolean;
};

type PrintRow = {
  height: number;
  cells: Array<{
    text: string;
    style: number;
    columnSpan: number;
    rowSpan: number;
    image?: { source: string; width: number; height: number; description: string } | null;
  }>;
};

export type PrintSheet = {
  widths: number[];
  styles: PrintCellStyle[];
  sections: Array<{ header: PrintRow[]; rows: PrintRow[] }>;
  page: {
    paper: 'Letter' | 'A4';
    orientation: 'portrait' | 'landscape';
    top: number;
    right: number;
    bottom: number;
    left: number;
  };
};

export type DocumentPrintPreview = {
  title: string;
  document: DocumentRecord | null;
  sheet: PrintSheet | null;
};

export function prepareDocumentPrint(type: string, id: string, signal: AbortSignal) {
  const path = '/api/documents/' + encodeURIComponent(type) + '/' + encodeURIComponent(id) + '/print-preview';
  return httpGet<DocumentPrintPreview>(path, undefined, { signal });
}
