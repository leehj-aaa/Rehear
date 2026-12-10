"""Content appraisal guidance for the presentation moves in Table 9."""

CONTENT_SCORE_FIELDS = ('organization', 'supporting_material', 'central_message', 'cer_validity')

# Each row follows CONTENT_SCORE_FIELDS in the same order as Table 9.
MOVE_APPRAISAL = {
    'Orientation': (
        'sequence from topic introduction to background or preview',
        'relevance of background evidence to the topic or problem',
        'clarity of the topic and scope',
        'whether the stated grounds justify a claim about the problem',
    ),
    'Rationale': (
        'connection between the problem or gap and the need for the study',
        'relevance and sufficiency of evidence for the problem or gap',
        'specificity and clarity of the research need',
        'whether the problem and available evidence warrant the stated research need',
    ),
    'Framework': (
        'order and connections among the concepts or components introduced',
        'relevance and sufficiency of grounds for selecting or applying the framework',
        'clarity of the framework and its role in the study',
        'whether the stated reasoning justifies how the framework is applied',
    ),
    'Purpose': (
        'connection among the objectives and research questions stated',
        'relevance and sufficiency of any grounds offered for the objective',
        'clarity and scope of the objective or question',
        'whether the stated grounds justify the choice of objective',
    ),
    'Methods': (
        'sequence and connections among the procedures described',
        'relevance and sufficiency of grounds for a methodological choice',
        'clarity of what was done and for what purpose',
        'whether the stated reasoning links the method to the research question or claimed inference',
    ),
    'Results': (
        'connection between the analysis or comparison and the reported finding',
        'relevance and sufficiency of observations or data supporting the finding',
        'clarity and scope of the key finding',
        'whether the data justify the stated conclusion, including its scope or causal interpretation',
    ),
    'Implication': (
        'connection between the finding and its stated implication',
        'relevance and sufficiency of findings or other grounds cited for the implication',
        'clarity of the contribution, application, or limitation stated',
        'whether the findings justify the stated implication or generalization',
    ),
    'Termination': (
        'connection between the closing statement and the preceding presentation',
        'relevance and sufficiency of evidence cited for a substantive closing claim',
        'clarity of the closing point when one is stated',
        'whether the stated grounds justify a substantive conclusion offered in closing',
    ),
}


def move_appraisal_instructions(*fields, move_definitions=None):
    """Render the move guidance for the content fields judged in this prompt."""
    columns = {field: CONTENT_SCORE_FIELDS.index(field) for field in fields}
    lines = [
        'First determine the function of the current utterance using the move classification guidance. '
        'Use the matching move below to decide which information to assess under the common scoring criteria. '
        'For Unknown, use the common criteria and only assess observable evidence.',
    ]
    for move, row in MOVE_APPRAISAL.items():
        label = f'{move} ({move_definitions[move]})' if move_definitions else move
        entries = (f'{field}: {row[column]}' if len(columns) > 1 else row[column]
                   for field, column in columns.items())
        lines.append(f'{label}: ' + '; '.join(entries) + '.')
    lines.append('The expected information guides assessment. An absent detail is not itself a weakness.')
    if 'supporting_material' in fields or 'cer_validity' in fields:
        lines.append(
            'Mark support or reasoning as unassessable for a topic, objective, or procedure stated by itself, '
            'or while the argument is still unfolding. In any move, score a completed claim weak only on the '
            'applicable criterion if the available evidence shows inadequate support or faulty reasoning.'
        )
    return '\n'.join(lines)
