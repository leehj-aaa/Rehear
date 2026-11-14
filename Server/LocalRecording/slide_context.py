"""Use local Windows OCR for PDF pages without a text layer."""

import base64
import json
import logging
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory


def with_pdf_ocr(extract_slides):
    def extract(path):
        # Use the same native PDF engine as the Unity importer. pypdf can spend
        # tens of seconds interpreting large decks before smart-start can return.
        slides = extract_local_pdf(path) if path.suffix.lower() == '.pdf' else extract_slides(path)
        if os.name != 'nt' or path.suffix.lower() != '.pdf':
            return slides
        missing = [slide.index for slide in slides if not slide.text.strip()]
        if not missing:
            return slides
        try:
            recognized = recognize_pdf_pages(path, missing)
        except (ImportError, OSError, RuntimeError, ValueError, subprocess.SubprocessError) as error:
            logging.getLogger(__name__).warning('Local PDF OCR unavailable: %s', type(error).__name__)
            return slides
        for index in missing:
            text = ' '.join(recognized.get(str(index), '').split())
            if text:
                slides[index] = slides[index].model_copy(update={
                    'title': text[:50], 'text': text[:2500], 'summary': text[:300],
                })
        return slides

    return extract


def extract_local_pdf(path):
    import pymupdf
    from odi.EVC.schema import SlideInfo

    with pymupdf.open(path) as pdf:
        if not pdf.is_pdf or pdf.needs_pass or not 0 < len(pdf) <= 100:
            raise ValueError('Expected an unlocked PDF of 1 to 100 pages')
        slides = []
        for index, page in enumerate(pdf):
            text = ' '.join(page.get_text().split())
            slides.append(SlideInfo(index=index, title=text[:50] if text else f'Slide {index + 1}',
                                    text=text[:2500], summary=text[:300]))
        return slides


def recognize_pdf_pages(path, indices):
    import pymupdf

    script = Path(__file__).with_name('recognize_slides.ps1').read_text(encoding='utf-8')
    command = base64.b64encode(script.encode('utf-16-le')).decode('ascii')
    with TemporaryDirectory(prefix='rehear-slide-ocr-') as staging:
        with pymupdf.open(path) as pdf:
            for index in indices:
                page = pdf[index]
                scale = 1800 / max(page.rect.width, page.rect.height)
                pixmap = page.get_pixmap(matrix=pymupdf.Matrix(scale, scale), alpha=False)
                pixmap.save(Path(staging) / f'{index}.png')
        process = subprocess.run(
            ['powershell.exe', '-NoProfile', '-NonInteractive', '-EncodedCommand', command],
            env={**os.environ, 'REHEAR_SLIDE_OCR_DIR': staging},
            check=True, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
            text=True, encoding='utf-8', timeout=20,
            creationflags=subprocess.CREATE_NO_WINDOW,
        )
        return json.loads(process.stdout)
