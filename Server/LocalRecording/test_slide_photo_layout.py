import unittest

import pymupdf

from slide_context import has_comparison_panels, has_composed_visual


class SlidePhotoLayoutTest(unittest.TestCase):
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
