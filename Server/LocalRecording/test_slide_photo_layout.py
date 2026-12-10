import base64
import json
import os
from pathlib import Path
from tempfile import TemporaryDirectory
from time import monotonic, sleep
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import httpx
import pymupdf

from slide_context import (
    SlideVisualReader, extract_local_pdf, has_comparison_panels, has_composed_visual, has_result_callout,
)


class SlidePhotoLayoutTest(unittest.TestCase):
    def test_slide_image_is_read_once_and_kept_out_of_evaluation_payload(self):
        from odi.EVC.evaluation import build_evaluation_payload

        with TemporaryDirectory() as folder, pymupdf.open() as deck:
            page = deck.new_page(width=800, height=450)
            page.insert_text((60, 60), 'Measured completion time by condition')
            page.draw_rect(pymupdf.Rect(110, 180, 180, 360), fill=(0, 0, 1))
            page.draw_rect(pymupdf.Rect(220, 240, 290, 360), fill=(1, 0, 0))
            path = Path(folder) / 'deck.pdf'
            deck.save(path)
            slides = extract_local_pdf(path)
        slide = slides[0]
        sent = []
        observation = 'The left blue bar is taller than the right red bar.'

        def reply(request):
            sent.append(json.loads(request.content)['messages'][1]['content'])
            return httpx.Response(200, json={'choices': [{'finish_reason': 'stop',
                'message': {'content': json.dumps({'evidence': observation})}}]})

        settings = {
            'QWEN_API_KEY': 'test-key', 'QWEN_MODEL': 'test-vision',
            'QWEN_BASE_URL': 'https://dashscope-intl.aliyuncs.com/compatible-mode/v1',
        }
        reader = SlideVisualReader()
        with patch.dict(os.environ, settings), httpx.Client(transport=httpx.MockTransport(reply)) as client:
            with reader.connection(client):
                deadline = monotonic() + 2
                while not (evidence := reader.read(slide)) and monotonic() < deadline:
                    sleep(.01)
                self.assertEqual(evidence, observation)
                self.assertEqual(reader.read(slide), observation)
        self.assertEqual(len(sent), 1)
        self.assertEqual(json.loads(sent[0][0]['text']), {'task': 'Extract visual evidence.'})
        image_url = sent[0][1]['image_url']['url']
        self.assertEqual(base64.b64decode(image_url.split(',', 1)[1]), slide.visual_image)
        self.assertTrue(slide.visual_image.startswith(b'\xff\xd8'))
        context = SimpleNamespace(current_slide_index=0, utterance_position='at_unit_end')
        metrics = SimpleNamespace(model_dump=lambda: {})
        payload = build_evaluation_payload(
            presentation_title='Test', slides=[slide.model_copy(update={'visual_evidence': evidence})],
            segment_notes=[], latest_speech='See the difference between the bars.',
            speech_metrics=metrics, context=context,
        )
        self.assertNotIn('visual_image', payload['current_slide'])
        self.assertEqual(payload['current_slide']['visual_evidence'], observation)
        self.assertEqual(slide.visual_evidence, '')

    @staticmethod
    def detailed_panel():
        width, height = 44, 80
        pixels = bytes(
            color
            for y in range(height)
            for x in range(width)
            for color in ((5 * x + 19 * y) % 256, (21 * x + 6 * y) % 256, (9 * x + 17 * y) % 256)
        )
        return pymupdf.Pixmap(pymupdf.csRGB, width, height, pixels, 0)

    def test_a_row_of_captioned_screens_is_a_visual_workflow(self):
        with pymupdf.open() as deck:
            page = deck.new_page(width=800, height=450)
            for left in (70, 345, 620):
                page.insert_image(pymupdf.Rect(left, 130, left + 110, 310), pixmap=self.detailed_panel())
            self.assertTrue(has_composed_visual(page, page.get_image_info(), 'A captioned workflow', 24))

    def test_small_decorations_do_not_make_a_visual_workflow(self):
        with pymupdf.open() as deck:
            page = deck.new_page(width=800, height=450)
            for left in (70, 345, 620):
                page.insert_image(pymupdf.Rect(left, 130, left + 35, 165), pixmap=self.detailed_panel())
            self.assertFalse(has_composed_visual(page, page.get_image_info(), 'A row of icons', 24))

    def test_a_substantial_captioned_image_can_trigger_a_photo(self):
        with pymupdf.open() as deck:
            page = deck.new_page(width=800, height=450)
            page.insert_image(pymupdf.Rect(390, 95, 665, 410), pixmap=self.detailed_panel(), keep_proportion=False)
            self.assertTrue(has_composed_visual(page, page.get_image_info(), 'Prototype with annotations', 16))

    def test_tiled_images_count_as_one_visual_when_they_cover_the_slide(self):
        for tile_gap, expected in ((95, True), (3, False)):
            with self.subTest(tile_gap=tile_gap), pymupdf.open() as deck:
                page = deck.new_page(width=800, height=450)
                for row in range(3):
                    for column in range(4):
                        left = 80 + column * tile_gap
                        top = 60 + row * tile_gap
                        page.insert_image(pymupdf.Rect(left, top, left + 88, top + 85),
                                          pixmap=self.detailed_panel(), keep_proportion=False)
                self.assertEqual(expected, has_composed_visual(page, page.get_image_info(), 'Visual examples', 11))

    def test_a_detailed_medium_image_can_trigger_a_photo(self):
        with pymupdf.open() as deck:
            page = deck.new_page(width=800, height=450)
            page.insert_image(pymupdf.Rect(350, 100, 647, 237),
                              pixmap=self.detailed_panel(), keep_proportion=False)
            self.assertTrue(has_composed_visual(page, page.get_image_info(), 'Image with caption', 9))

    def test_result_callouts_need_a_visible_finding(self):
        for heading, body, size, figure, expected in (
            ('Results', '28% faster', 36, False, True),
            ('Main finding', 'Response time decreased', 23, False, True),
            ('Comparison', '', 23, True, True),
            ('Expected results', '28% faster', 36, False, False),
            ('Results', '28% faster', 13, False, False),
            ('Results', '2026', 36, False, False),
            ('Agenda', '28% faster', 36, False, False),
        ):
            with self.subTest(heading=heading, body=body, size=size, figure=figure), pymupdf.open() as deck:
                page = deck.new_page(width=800, height=450)
                page.insert_text((60, 60), heading, fontsize=26)
                if body:
                    page.insert_text((60, 220), body, fontsize=size)
                lines = [line for block in page.get_text('dict')['blocks'] for line in block.get('lines', [])]
                self.assertEqual(expected, has_result_callout(page, lines, figure))

    def test_matching_comparison_headings_need_distinct_content(self):
        with pymupdf.open() as deck:
            page = deck.new_page(width=800, height=450)
            page.insert_text((80, 145), 'BEFORE')
            page.insert_text((425, 145), 'AFTER')
            page.insert_text((80, 180), 'The original prompt assumes the outcome.')

            def is_comparison():
                lines = [line for block in page.get_text('dict')['blocks'] for line in block.get('lines', [])]
                return has_comparison_panels(page, lines)

            self.assertFalse(is_comparison())
            page.insert_text((425, 180), 'The revised prompt asks for observations.')
            self.assertTrue(is_comparison())
