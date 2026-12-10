import asyncio
import unittest
from types import SimpleNamespace
from unittest.mock import patch

import server


class StudyAppraisalTests(unittest.TestCase):
    def test_scrutiny_score_uses_the_same_bias_reference_as_valence(self):
        from odi.EVC import behavior_engine, pipeline, state_engine
        from odi.EVC.schema import AudienceState, SmartStartOptions

        options = SmartStartOptions(presentation_title='Scrutiny preference', audience_count=10)
        audience = state_engine.initialize_audiences(options, 17)
        scheduler = pipeline.AudienceReactionScheduler(audience, 17, .5, .5)
        scrutiny = next(clip for clip in scheduler.catalog.core if clip.critical)
        ordinary = scrutiny.model_copy(update={'critical': False})
        reference = state_engine.STUDY_MEDIAN_CRITICAL_BIAS
        agent = audience[0]

        def preference(bias, valence, clip):
            profile = agent.profile.model_copy(update={'critical_bias': bias})
            listener = agent.model_copy(update={'profile': profile,
                'state': AudienceState(E=.40, V=valence, C=.25)})
            _, details = behavior_engine.score_core_candidate(listener, clip, 'E', 'positive')
            return details['preference']

        for bias, expected in ((.258, -.0415), (reference, 0.), (.361, .010), (.410, .0345)):
            with self.subTest(bias=bias):
                self.assertAlmostEqual(preference(bias, .33, scrutiny), expected)
        self.assertAlmostEqual(preference(.410, .335, scrutiny), .0345)
        self.assertEqual(preference(.410, .34, scrutiny), 0.)
        self.assertEqual(preference(.410, .33, ordinary), 0.)

    def test_split_research_method_is_appraised_only_with_spoken_anchors(self):
        from jev_provider import explicit_research_appraisal

        sample = '설문조사 대상은 도구를 사용하고 있는 대학생.'
        state = {'current_thought': sample, 'continuous_speech': sample,
                 'earlier_study_aim': '도구 도입 이전과 비교하여 변화했는지 검토합니다.'}
        self.assertEqual(explicit_research_appraisal(state, '대학생.', .88), 'specific_concern')
        self.assertEqual(explicit_research_appraisal({**state, 'earlier_study_aim': ''}, '대학생.', .88), '')
        self.assertEqual(explicit_research_appraisal(state, '대학생.', .58), '')
        state['continuous_speech'] = '비교군을 포함합니다. ' + sample
        self.assertEqual(explicit_research_appraisal(state, '대학생.', .88), '')

        item = '설문에서 도구 사용 빈도는 얼마나 됩니까?'
        state = {'current_thought': item, 'continuous_speech': item}
        self.assertEqual(explicit_research_appraisal(state, '빈도는 얼마나 됩니까?', .88), 'good_fit')
        self.assertEqual(explicit_research_appraisal(state, '됩니까?', .88), '')

    @classmethod
    def setUpClass(cls):
        with (patch.object(server, 'load_settings'),
              patch.dict('os.environ', {'TYPESAFE_API_KEY': 'study-appraisal-test'})):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

    def test_better_content_does_not_lower_engagement_or_clarity_for_low_traits(self):
        from odi.EVC import pipeline, reaction_scheduler, state_engine
        from odi.EVC.schema import MtDtEvaluation, SmartStartOptions, SpeechMetrics
        from study_appraisal import constrain_engagement

        agent = state_engine.initialize_audiences(SmartStartOptions(presentation_title='Weight test'), 7)[0]
        agent.profile.topic_interest = .22
        agent.profile.prior_knowledge = .26
        metrics = SpeechMetrics(duration_s=2.5, word_count=12, speech_rate_wps=4.8, pause_count=0,
                                pause_total_s=0, filler_count=0, repeated_word_count=0,
                                avg_confidence=.95, vocal_delivery_score=.2)

        def evaluate(organization, *, constrained=False):
            appraisal = MtDtEvaluation.model_validate({
                'move': 'Results', 'segment_note': 'The first and second results.', 'short_reason': '',
                'content': dict(organization=organization, supporting_material=0., central_message=.2,
                                cer_validity=0.),
                'delivery': dict(language_clarity=.3, vocal_delivery=.2, gaze_delivery=0.,
                                 slide_speech_alignment=0.),
                'missing_inputs': [],
            })
            delta = pipeline.compute_study_speech_delta(appraisal, metrics).common
            if constrained:
                delta = constrain_engagement(delta, penalty=.05, ceiling=.10)
            state, _ = reaction_scheduler.update_audience_state(
                agent, delta, .5, .5, study_population=True, speech_duration_s=metrics.duration_s)
            return state

        weaker, stronger = evaluate(.2), evaluate(.6)
        self.assertGreater(stronger.E, weaker.E)
        self.assertGreater(stronger.C, weaker.C)
        weaker_capped, stronger_capped = evaluate(.2, constrained=True), evaluate(.6, constrained=True)
        self.assertAlmostEqual(weaker_capped.E, stronger_capped.E)
        self.assertLess(stronger_capped.E, stronger.E)

    def test_corroborated_mechanism_can_earn_approval_with_missing_report_scores(self):
        from odi.EVC.schema import SpeechMetrics
        from note_taking import install_recording_evidence
        metrics = SpeechMetrics(duration_s=1.2, word_count=3, speech_rate_wps=2.5, pause_count=0,
            pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.9, vocal_delivery_score=.4)
        basis = 'basis_review:mechanism_to_outcome|content_context:joined_captures'
        for reason, scores, expected in (
            (basis + '|speech_point:understood', None, ''),
            (basis + '|speech_point:approval|corroborated_explanation', None, 'approval'),
            (basis + '|speech_point:approval|corroborated_explanation', SimpleNamespace(cer_validity=-.30), 'doubt'),
        ):
            with self.subTest(reason=reason, scores=scores):
                async def evaluate():
                    missing = ['supporting_material'] if scores else ['supporting_material', 'cer_validity']
                    return SimpleNamespace(short_reason=reason, confidence=.9, missing_inputs=missing, content=scores), metrics, []

                pipeline = SimpleNamespace(evaluate_presentation_segment=evaluate)
                install_recording_evidence(pipeline, use_scored_points=True)
                _, annotated, _ = asyncio.run(pipeline.evaluate_presentation_segment())
                self.assertEqual(annotated.scored_verdict, expected)

    def test_joined_recognition_supports_one_approval_and_blocks_unreliable_positive_valence(self):
        from uuid import uuid4
        from jev_provider import transcript_context
        from note_taking import install_recording_evidence
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, MtDtEvaluation, SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.state_engine import initialize_audiences

        assessment = MtDtEvaluation.model_validate({
            'move': 'Results', 'segment_note': 'in both groups.',
            'short_reason': ('recording_cue:key_evidence|speech_point:approval|argument_relation:grounded|'
                             'content_context:joined_captures'),
            'content': dict(organization=0, supporting_material=.32, central_message=.22, cer_validity=.34),
            'delivery': dict(language_clarity=.4, vocal_delivery=0, gaze_delivery=0, slide_speech_alignment=0),
            'missing_inputs': [],
        })
        for position, preceding, age, confidence, expected in (
            ('utterance_boundary', 'during_speech', 1.5, .59, True),
            ('utterance_boundary', 'utterance_boundary', 1.5, .59, False),
            ('utterance_boundary', 'during_speech', 4.1, .59, False),
            ('utterance_boundary', 'during_speech', 1.5, .43, False),
            ('silence_or_pause', 'during_speech', 1.5, .93, False),
        ):
            with self.subTest(position=position, preceding=preceding, age=age, confidence=confidence):
                context = SegmentContext(client_time_s=30., utterance_position=position)
                speech = SpeechMetrics(duration_s=1.5, word_count=3, speech_rate_wps=2, pause_count=0,
                    pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=confidence,
                    vocal_delivery_score=0)

                async def evaluate(**kwargs):
                    return assessment, speech, []

                wrapped = SimpleNamespace(evaluate_presentation_segment=evaluate)
                install_recording_evidence(wrapped, use_scored_points=True)
                token = transcript_context.set((('The same measured improvement appeared',), 'en-US', (),
                                                (preceding,), (), (), ((30. - age, 5, .93),)))
                try:
                    _, metrics, _ = asyncio.run(wrapped.evaluate_presentation_segment(
                        context=context, stt_result=SimpleNamespace(transcript='in both groups.', words=[])))
                finally:
                    transcript_context.reset(token)
                self.assertEqual(metrics.approval_from_joined_recognition, expected)
                self.assertEqual(metrics.scored_verdict, 'approval' if expected else '')
                delta = pipeline.compute_study_speech_delta(assessment, metrics)
                self.assertEqual(delta.content.V > 0, expected)
                if not expected:
                    continue
                opts = SmartStartOptions(presentation_title='Joined appraisal fixture', audience_count=10, seed=7)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(opts, 7), 7, .5, .5)
                scheduler.last_time = 30.
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.35, C=.25, V=0.)
                scheduler.publish(Evidence(1, delta.common, context, metrics, '', content_valence=delta.content.V))
                session = uuid4()
                verdicts = []
                for index in range(17):
                    response = scheduler.tick(session, ReactionRequest(request_id=uuid4(), client_time_s=30. + .14 * index))
                    if response.study_decision and response.study_decision.intended_trigger == 'speech_point_approval':
                        verdicts.append(response)
                self.assertEqual(len(verdicts), 1)
                self.assertEqual(len({command.agent_id for command in verdicts[0].commands}), 1)
                self.assertEqual({command.layer for command in verdicts[0].commands}, {'Body', 'Face'})

    def test_grounded_verdict_can_use_authored_motion_at_neutral_valence(self):
        from uuid import uuid4
        from odi.EVC.schema import AudienceState, UnityCommand
        from strong_reactions import AGREE, SKEPTICAL, StrongReactions

        for trigger, relation, verdict, strength, expected in (
            ('speech_point_approval', 'grounded', 'approval', .22, AGREE),
            ('critical_content', 'unsupported', 'doubt', -.24, SKEPTICAL),
            ('speech_point_approval', '', '', None, 'AL_01.agreement_nod'),
        ):
            with self.subTest(relation=relation):
                state = AudienceState(E=.35, V=.02, C=.25)
                agent = SimpleNamespace(agent_id='audience_01', state=state,
                                        profile=SimpleNamespace(critical_bias=.46))
                listener = SimpleNamespace(agent=agent, action='', action_until=0)
                scheduler = SimpleNamespace(listeners={agent.agent_id: listener},
                                            last_publish_step=1, last_evaluation_end=0.)
                evidence = SimpleNamespace(step=1, is_quiet=False,
                    context=SimpleNamespace(utterance_position='utterance_boundary', client_time_s=25.,
                                            current_slide_index=0),
                    metrics=SimpleNamespace(scored_verdict=verdict, argument_relation=relation,
                                            argument_strength=strength, avg_confidence=.91))
                trace = SimpleNamespace(intended_trigger=trigger)
                body = UnityCommand(agent_id=agent.agent_id, start_time=25.1, layer='Body',
                    action_id='body.agreement_nod', duration=1.5, sync_group=uuid4(),
                    selected_behavior_id='AL_01', selected_variation_id='AL_01.agreement_nod',
                    priority=60, intensity=.8, blend_mode='override')
                _, commands, _ = StrongReactions().apply(scheduler, listener, evidence, 25.1,
                    (SimpleNamespace(), [body], trace), ('', 0))
                self.assertEqual(commands[0].selected_variation_id, expected)

    def test_nearby_content_reactions_are_staggered_without_splitting_body_and_face(self):
        from uuid import uuid4
        from odi.EVC import pipeline
        from odi.EVC.schema import SmartStartOptions, UnityCommand
        from odi.EVC.state_engine import initialize_audiences

        options = SmartStartOptions(presentation_title='Timing', audience_count=10)
        scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 17), 17, .5, .5)
        scheduler.last_publish_step = 1
        evidence = SimpleNamespace(is_quiet=False, step=1)
        a, b, *_ = scheduler.listeners
        def command(actor, layer, start):
            return UnityCommand(agent_id=actor, start_time=start, layer=layer,
                action_id=layer.lower() + '.test', duration=1.5, sync_group=uuid4(), priority=60,
                intensity=.8, selected_behavior_id='CT_01', selected_variation_id='CT_01.comprehension_nod',
                blend_mode='override')
        first = [command(a, 'Body', 25.1)]
        scheduler._pace_content_reactions(evidence, 25., (SimpleNamespace(), first, None))
        second = [command(b, 'Face', 25.3), command(b, 'Body', 25.4)]
        _, spaced, _ = scheduler._pace_content_reactions(evidence, 25.2, (SimpleNamespace(), second, None))
        self.assertAlmostEqual(spaced[0].start_time, 25.62)
        self.assertAlmostEqual(spaced[1].start_time - spaced[0].start_time, .10)

        scheduler.last_content_reaction = (float('-inf'), None, None)
        evidence.metrics = SimpleNamespace(recording_intelligible=True, avg_confidence=.92,
                                           understood_point=True, recording_cue='key_claim')
        main = SimpleNamespace(intended_trigger='speech_point_key_understood', evidence_steps=[1])
        peer = SimpleNamespace(intended_trigger='reserved_evaluation', evidence_steps=[1])
        scheduler._pace_content_reactions(evidence, 25., (SimpleNamespace(), first, main))
        _, shared, _ = scheduler._pace_content_reactions(evidence, 25.2, (SimpleNamespace(), second, peer))
        self.assertAlmostEqual(shared[0].start_time, 25.3)
        self.assertAlmostEqual(shared[1].start_time, 25.4)

        # A previously scheduled review/recording motion must not strand the first
        # understanding cue outside the current phrase's speaking turn.
        scheduler.last_content_reaction = (26.1, a, 0)
        key_nod = [command(b, 'Body', 25.3)]
        _, prompt, _ = scheduler._pace_content_reactions(evidence, 25.2, (SimpleNamespace(), key_nod, main))
        self.assertAlmostEqual(prompt[0].start_time, 25.48)
        self.assertEqual(scheduler.last_content_reaction, (26.1, a, 0))
        for trigger in ('speech_point_approval', 'critical_content'):
            main.intended_trigger = trigger
            _, verdict, _ = scheduler._pace_content_reactions(evidence, 25.2, (SimpleNamespace(), second, main), b)
            self.assertAlmostEqual(verdict[0].start_time, 25.48)
            self.assertAlmostEqual(verdict[1].start_time - verdict[0].start_time, .10)

    def test_study_personas_have_distinct_priors_and_content_response_curves(self):
        from odi.EVC import session_store
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import update_audience_state

        options = SmartStartOptions(presentation_title='Persona response', audience_count=10)
        agents = session_store.initialize_audiences(options, 18)
        repeated = session_store.initialize_audiences(options, 18)
        self.assertEqual([a.state for a in agents], [a.state for a in repeated])
        self.assertEqual(len({round(a.state.E, 3) for a in agents}), 10)
        self.assertEqual(len({round(a.state.C, 3) for a in agents}), 10)
        self.assertTrue(all(a.state.V == 0. for a in agents))
        self.assertTrue(all(abs(a.state.E) < .34 and abs(a.state.C) < .34 for a in agents))
        for agent in agents:
            unchanged, _ = update_audience_state(agent, AudienceState(E=0., C=0., V=0.),
                                                  .5, .5, study_population=True, speech_duration_s=60.)
            self.assertAlmostEqual(unchanged.E, agent.state.E)
            self.assertAlmostEqual(unchanged.C, agent.state.C)
            self.assertEqual(unchanged.V, 0.)
        interest = sorted(a.profile.topic_interest for a in agents)
        knowledge = sorted(a.profile.prior_knowledge for a in agents)
        self.assertLessEqual(interest[0], .25)
        self.assertGreaterEqual(interest[-1], .75)
        self.assertGreaterEqual(max(a.profile.critical_bias for a in agents), .70)
        self.assertAlmostEqual(sum(interest) / len(agents), .50)
        self.assertAlmostEqual(sum(knowledge) / len(agents), .50)
        biased_options = SmartStartOptions(presentation_title='Mixed room', audience_count=10,
                                          topic_interest=.25, prior_knowledge=.75)
        biased_agents = session_store.initialize_audiences(biased_options, 18)
        for field, center in (('topic_interest', .25), ('prior_knowledge', .75)):
            trait = [getattr(a.profile, field) for a in biased_agents]
            self.assertTrue(all(0 < value < 1 for value in trait))
            self.assertEqual(len(set(trait)), 10)
            self.assertAlmostEqual(sum(trait) / len(trait), center)

        original = agents[0]
        state = AudienceState(E=0, C=0, V=0)

        def person(interest, knowledge, bias):
            profile = original.profile.model_copy(update={
                'topic_interest': interest, 'prior_knowledge': knowledge,
                'critical_bias': bias, 'responsiveness': .55,
            })
            return original.model_copy(update={'profile': profile, 'state': state})

        def observe(agent, amount, valence):
            return update_audience_state(agent, AudienceState(E=amount, C=amount, V=valence),
                .5, .5, study_population=True, speech_duration_s=2., content_valence=valence)[0]

        invested = person(.66, .36, .26)
        expert = person(.34, .64, .715)
        weak_invested, weak_expert = observe(invested, .12, .20), observe(expert, .12, .20)
        clear_invested, clear_expert = observe(invested, .45, .60), observe(expert, .45, .60)
        self.assertGreater(weak_invested.E, weak_expert.E)
        self.assertGreater(weak_expert.C, weak_invested.C)
        self.assertGreater(clear_expert.C, weak_expert.C)
        self.assertGreater(clear_invested.C, weak_invested.C)
        self.assertGreater(weak_invested.V, weak_expert.V)
        self.assertGreater(clear_expert.V, 0)
        self.assertLess(observe(expert, -.3, -.60).V, observe(invested, -.3, -.60).V)
        self.assertEqual(observe(expert, .45, 0).V, 0)

        faster = invested.model_copy(update={'profile': invested.profile.model_copy(update={'responsiveness': .75})})
        slower = invested.model_copy(update={'profile': invested.profile.model_copy(update={'responsiveness': .40})})
        self.assertEqual(observe(faster, .45, .60), observe(slower, .45, .60))
        self.assertEqual(observe(faster, -.30, -.60), observe(slower, -.30, -.60))

    def test_axial_input_weights_are_normalized_before_applying_context(self):
        from odi.EVC.schema import MtDtEvaluation
        from odi.EVC.state_engine import compute_study_speech_delta

        evaluation = MtDtEvaluation.model_validate({
            'move': 'Results', 'segment_note': 'Normalized inputs', 'short_reason': '',
            'confidence': 1., 'missing_inputs': [],
            'content': dict(organization=.5, supporting_material=0., central_message=.5, cer_validity=0.),
            'delivery': dict(language_clarity=1., vocal_delivery=1., gaze_delivery=1., slide_speech_alignment=1.),
        })
        metrics = SimpleNamespace(word_count=10, avg_confidence=1., vocal_delivery_score=1.,
                                  recording_intelligible=True, understood_point=True, basis_review='open_grounds')
        neutral_metrics = SimpleNamespace(word_count=10, avg_confidence=1., vocal_delivery_score=1.)
        moderate = compute_study_speech_delta(evaluation, neutral_metrics)
        self.assertAlmostEqual(moderate.content.C, 1. / 3.)
        self.assertAlmostEqual(moderate.delivery.E, 1.)
        self.assertAlmostEqual(moderate.delivery.C, 1.)

        mixed = evaluation.model_copy(update={'content': evaluation.content.model_copy(update={
            'organization': 1., 'central_message': 1., 'supporting_material': -1., 'cer_validity': -1.,
        })})
        result = compute_study_speech_delta(mixed, metrics)
        self.assertAlmostEqual(result.content.C, .4)
        self.assertAlmostEqual(result.content.V, -.8)
        missing = mixed.model_copy(update={'missing_inputs': ['supporting_material']})
        self.assertAlmostEqual(compute_study_speech_delta(missing, metrics).content.V, -.8)
        neutral = mixed.model_copy(update={'content': mixed.content.model_copy(update={'supporting_material': 0.})})
        self.assertAlmostEqual(compute_study_speech_delta(neutral, metrics).content.V, -.4)
        delivery_only = mixed.model_copy(update={'missing_inputs': ['organization', 'central_message']})
        self.assertAlmostEqual(compute_study_speech_delta(delivery_only, metrics).common.E, 1.)
        no_engagement = delivery_only.model_copy(update={'missing_inputs': delivery_only.missing_inputs + [
            'language_clarity', 'vocal_delivery', 'gaze_delivery',
        ]})
        self.assertAlmostEqual(compute_study_speech_delta(no_engagement, neutral_metrics).common.E, 0.)

    def test_negative_content_requires_assessable_evidence(self):
        from odi.EVC.schema import MtDtEvaluation
        from odi.EVC.state_engine import compute_study_speech_delta

        assessment = MtDtEvaluation.model_validate({
            'move': 'Results', 'segment_note': '', 'short_reason': '', 'missing_inputs': [],
            'content': dict(organization=.4, supporting_material=-.8, central_message=.4, cer_validity=-.8),
            'delivery': dict(language_clarity=.4, vocal_delivery=.4, gaze_delivery=.4, slide_speech_alignment=.4),
        })
        for confidence in (.2, .8):
            with self.subTest(confidence=confidence):
                evaluation = assessment.model_copy(update={'confidence': confidence})
                metrics = SimpleNamespace(word_count=12, avg_confidence=.9, recording_intelligible=True,
                                          understood_point=True, recording_cue='result')
                self.assertEqual(compute_study_speech_delta(evaluation, metrics).content.V, 0.)
                metrics.critical_issue = True
                self.assertLessEqual(compute_study_speech_delta(evaluation, metrics).content.V, -.60)
                metrics.recording_intelligible = False
                self.assertEqual(compute_study_speech_delta(evaluation, metrics).content.V, 0.)

    def test_neutral_delivery_does_not_build_weak_passage_evidence(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        options = SmartStartOptions(presentation_title='Routine delivery', audience_count=10)
        metrics = SimpleNamespace(avg_confidence=.9, word_count=10)
        for score, expected in ((0., 0), (-.1, 5)):
            with self.subTest(score=score):
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 17), 17, .5, .5)
                with patch.object(scheduler, '_ordinary_spoken_passage', return_value=True):
                    for step in range(5):
                        context = SegmentContext(client_time_s=step * 3.)
                        evidence = Evidence(step, AudienceState(E=score, V=0., C=0.), context, metrics, '')
                        result = scheduler._limit_ordinary_engagement(evidence)
                self.assertEqual(scheduler.ordinary_weak_samples, expected)
                self.assertAlmostEqual(result.delta.E, 0. if score == 0. else -.16)

    def test_positive_clarity_is_attenuated_only_below_own_engagement_baseline(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Clarity', audience_count=10), 17)[0]

        def observe(interest, previous_engagement):
            profile = agent.profile.model_copy(update={'topic_interest': interest, 'prior_knowledge': .5})
            current = agent.model_copy(update={'profile': profile,
                'state': AudienceState(E=previous_engagement, V=0., C=0.)})
            state, _ = update_audience_state(current, AudienceState(E=0., V=0., C=.6),
                                             .5, .5, study_population=True, speech_duration_s=8.)
            return state.C

        self.assertAlmostEqual(observe(.22, -.28), .21)
        self.assertAlmostEqual(observe(.78, .28), .21)
        self.assertLess(observe(.22, -.5), .21)

    def test_valence_retains_prior_for_short_maximum_evidence(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Retention', audience_count=10), 17)[0]
        agent.state = AudienceState(E=0., V=.4, C=0.)
        delta = AudienceState(E=0., V=0., C=0.)
        for evidence in (.08, 1.):
            with self.subTest(evidence=evidence):
                state, _ = update_audience_state(agent, delta, .5, .5, study_population=True,
                                                  speech_duration_s=.5, content_valence=evidence)
                if evidence == 1.:
                    self.assertAlmostEqual(state.V, 1. - .6 * .30 ** (.5 / 2.5))
                else:
                    bias = agent.profile.critical_bias
                    target = .08 - (bias - .341) * .08 * .92
                    self.assertAlmostEqual(state.V, target + (.4 - target) * .65 ** (.5 / 8.))

    def test_low_voice_level_reduces_vocal_delivery_and_engagement_only(self):
        from note_taking import install_recording_evidence
        from odi.EVC.schema import MtDtEvaluation, SpeechMetrics
        from odi.EVC.state_engine import compute_study_speech_delta

        evaluation = MtDtEvaluation.model_validate({
            'move': 'Results', 'segment_note': 'The result was stable.', 'short_reason': '',
            'content': dict(organization=0, supporting_material=0, central_message=0, cer_validity=0),
            'delivery': dict(language_clarity=.20, vocal_delivery=.40, gaze_delivery=0, slide_speech_alignment=0),
            'missing_inputs': [],
        })
        metrics = SpeechMetrics(duration_s=2., word_count=4, speech_rate_wps=2., pause_count=0,
            pause_total_s=0., filler_count=0, repeated_word_count=0, avg_confidence=.9, vocal_delivery_score=.40)
        stt = SimpleNamespace(transcript='The result was stable.', words=[])

        async def evaluate(**kwargs):
            return evaluation, metrics, []

        baseline = compute_study_speech_delta(evaluation, metrics)
        for use_scored_points in (True, False):
            wrapper = SimpleNamespace(evaluate_presentation_segment=evaluate)
            install_recording_evidence(wrapper, use_scored_points=use_scored_points)
            for level, expected in ((None, .40), (-25., .40), (-42., .40), (-45., .325), (-55., .25)):
                with self.subTest(use_scored_points=use_scored_points, level=level):
                    with patch('note_taking.voiced_audio_features', return_value=(level, None, None)):
                        assessed, annotated, _ = asyncio.run(wrapper.evaluate_presentation_segment(stt_result=stt))
                    delta = compute_study_speech_delta(assessed, annotated)
                    self.assertAlmostEqual(assessed.delivery.vocal_delivery, expected)
                    self.assertAlmostEqual(annotated.vocal_delivery_score, .40)
                    self.assertAlmostEqual(delta.delivery.E, baseline.delivery.E - (.40 - expected))
                    self.assertAlmostEqual(delta.common.E, baseline.common.E - .55 * (.40 - expected))
                    self.assertEqual(delta.common.C, baseline.common.C)
                    self.assertEqual(delta.content.V, baseline.content.V)

    def test_sustained_silence_is_scored_without_transcription_or_duplicate_duration(self):
        from uuid import uuid4
        from odi.EVC import pipeline
        from odi.EVC.report_aggregation import aggregate_report
        from odi.EVC.report_schema import ReportSegmentRecord
        from odi.EVC.schema import SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.session_store import SessionStore

        async def run():
            store = SessionStore()
            session = await pipeline.create_pipeline_session(
                SmartStartOptions(presentation_title='Silence test', audience_count=10, independent_reactions=True),
                store=store,
            )
            args = dict(session_id=session.session_id, token=session.session_token, request_id=uuid4(),
                        expected_step=0, context=SegmentContext(utterance_position='silence_or_pause', client_time_s=6),
                        audio_path=None, quiet_seconds=4, store=store)
            with patch.object(pipeline, 'transcribe_audio') as transcribe:
                result = await pipeline.update_pipeline(**args)
                retried = await pipeline.update_pipeline(**args)
                transcribe.assert_not_called()
            record = await store.get_authorized_session(session.session_id, session.session_token)
            return result, retried, record

        result, retried, record = asyncio.run(run())
        self.assertIs(result, retried)
        self.assertEqual(record.sustained_silence_seconds, 4)
        self.assertEqual(record.transcript_segments, [])
        self.assertEqual(result.evaluation.delivery.vocal_delivery, -.30)
        self.assertNotIn('vocal_delivery', result.evaluation.missing_inputs)
        self.assertIn('supporting_material', result.evaluation.missing_inputs)
        self.assertEqual(result.delta.content.V, 0)

        spoken = ReportSegmentRecord(
            step=2, client_time_s=10, slide_index=0, transcript='The result was stable.',
            evaluation=result.evaluation.model_copy(update={
                'delivery': result.evaluation.delivery.model_copy(update={'vocal_delivery': .40}),
            }),
            speech_metrics=SpeechMetrics(duration_s=4, word_count=4, speech_rate_wps=1, pause_count=0,
                pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.9, vocal_delivery_score=.40),
            evc_state=result.evc_state,
        )
        def delivery_after(seconds):
            return aggregate_report(segments=[spoken], sustained_silence_seconds=seconds).detail_analysis.delivery_analysis
        base = delivery_after(0)
        paused = delivery_after(record.sustained_silence_seconds)
        self.assertEqual(base['vocal_delivery'], 70)
        self.assertEqual(paused['vocal_delivery'], 62)
        self.assertLess(delivery_after(12)['vocal_delivery'], paused['vocal_delivery'])
        self.assertEqual({**paused, 'vocal_delivery': base['vocal_delivery']}, base)

    def test_gaze_changes_engagement_without_changing_the_content_verdict(self):
        from odi.EVC.schema import MtDtEvaluation
        from odi.EVC.state_engine import compute_study_speech_delta

        evaluation = MtDtEvaluation.model_validate({
            'move': 'Purpose', 'segment_note': 'comparison evidence', 'short_reason': '',
            'content': dict(organization=0, supporting_material=0, central_message=0, cer_validity=0),
            'delivery': dict(language_clarity=.2, vocal_delivery=.2, gaze_delivery=-.65, slide_speech_alignment=.2),
            'missing_inputs': ['supporting_material', 'cer_validity'],
        })
        metrics = SimpleNamespace(avg_confidence=.9, word_count=10, recording_intelligible=True, scored_verdict='')
        looking_away = compute_study_speech_delta(evaluation, metrics)
        facing = evaluation.model_copy(update={'delivery': evaluation.delivery.model_copy(update={'gaze_delivery': .5})})
        looking_at_room = compute_study_speech_delta(facing, metrics)
        self.assertEqual(looking_away.common.V, 0)
        self.assertEqual(looking_at_room.common.V, 0)
        self.assertGreater(looking_at_room.common.E, looking_away.common.E)
        self.assertLess(looking_at_room.common.E - looking_away.common.E, .2)
        metrics.scored_verdict = 'approval'
        self.assertGreater(compute_study_speech_delta(evaluation, metrics).common.V, .2)
        metrics.scored_verdict = 'doubt'
        self.assertLess(compute_study_speech_delta(facing, metrics).common.V, -.2)
        metrics.scored_verdict = ''
        metrics.argument_relation = 'limited'
        self.assertEqual(compute_study_speech_delta(facing, metrics).content.V, 0.)
        metrics.argument_strength = -.24
        self.assertAlmostEqual(compute_study_speech_delta(facing, metrics).content.V, -.45)
        metrics.critical_issue = True
        self.assertAlmostEqual(compute_study_speech_delta(facing, metrics).content.V, -.60)
        metrics.separate_response = True
        self.assertEqual(compute_study_speech_delta(facing, metrics).content.V, 0.)

    def test_same_listener_changes_valence_with_repair_and_counterevidence(self):
        from odi.EVC.schema import AudienceState, MtDtEvaluation, SmartStartOptions
        from odi.EVC.state_engine import compute_study_speech_delta, initialize_audiences, update_audience_state

        assessment = MtDtEvaluation.model_validate({
            'move': 'Rationale', 'segment_note': 'test', 'short_reason': '',
            'content': dict(organization=0, supporting_material=0, central_message=0, cer_validity=0),
            'delivery': dict(language_clarity=.2, vocal_delivery=.2, gaze_delivery=0, slide_speech_alignment=0),
            'missing_inputs': ['supporting_material', 'cer_validity'],
        })
        agent = initialize_audiences(SmartStartOptions(presentation_title='Review', audience_count=10), 18)[0]
        agent.state = AudienceState(E=0, V=0, C=0)
        agent.profile = agent.profile.model_copy(update={'critical_bias': .34})
        metrics = SimpleNamespace(recording_intelligible=True, understood_point=True, avg_confidence=.92,
                                  word_count=3, scored_verdict='', recording_cue='key_claim', basis_review='')
        def observe():
            delta = compute_study_speech_delta(assessment, metrics)
            agent.state, _ = update_audience_state(agent, delta.common, .5, .5, study_population=True,
                                                    speech_duration_s=1.2, content_valence=delta.content.V)
            return agent.state.V

        self.assertEqual(observe(), 0.)
        metrics.basis_review = 'mechanism_to_outcome'
        supporting = observe()
        self.assertGreater(supporting, 0.)
        metrics.basis_review = 'unverified_design_effect'
        concern = observe()
        self.assertLess(concern, supporting)
        metrics.scored_verdict = 'doubt'
        doubtful = observe()
        self.assertLess(doubtful, min(0., concern))
        metrics.basis_review = ''
        metrics.scored_verdict = 'approval'
        repaired = observe()
        self.assertGreater(repaired, doubtful)
        metrics.scored_verdict = ''
        metrics.design_appraisal = 'specific_concern'
        metrics.semantic_confusion = True
        uncertain = observe()
        self.assertLess(uncertain, repaired)
        metrics.design_appraisal = 'good_fit'
        metrics.semantic_confusion = False
        self.assertGreater(observe(), uncertain)

    def test_judged_content_moves_listeners_differently_and_by_spoken_duration(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Comparison', audience_count=10), 18)[0]
        agent.state = AudienceState(E=0, V=0, C=0)
        delta = AudienceState(E=0, V=.3, C=0)

        def update(listener, duration):
            return update_audience_state(listener, delta, .5, .5, study_population=True,
                                         speech_duration_s=duration, content_valence=.35)[0]

        warm = agent.model_copy(update={'profile': agent.profile.model_copy(update={'critical_bias': .2})})
        critical = agent.model_copy(update={'profile': agent.profile.model_copy(update={'critical_bias': .7})})
        self.assertGreater(update(warm, 2).V, update(critical, 2).V)
        after_one = warm.model_copy(update={'state': update(warm, 1)})
        self.assertAlmostEqual(update(after_one, 1).V, update(warm, 2).V)

        neutral = warm.model_copy(update={'state': AudienceState(E=0, V=.4, C=0)})
        after_neutral, _ = update_audience_state(neutral, delta.model_copy(update={'V': 0}), .5, .5,
            study_population=True, speech_duration_s=15, content_valence=0)
        self.assertAlmostEqual(after_neutral.V, .4 * .65 ** (15. / 8.))

    def test_weak_support_depends_on_critical_bias_independently_of_prior_knowledge(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Weak support', audience_count=10), 18)[0]
        agent.state = AudienceState(E=0, V=0, C=0)
        delta = AudienceState(E=0, V=.20, C=.25)

        def assess(knowledge, bias):
            profile = agent.profile.model_copy(update={'prior_knowledge': knowledge, 'critical_bias': bias})
            listener = agent.model_copy(update={'profile': profile})
            return update_audience_state(listener, delta, .5, .5, study_population=True,
                                         speech_duration_s=2.5, content_valence=.20)[0]

        novice, knowledgeable = assess(.25, .34), assess(.75, .34)
        self.assertAlmostEqual(novice.V, knowledgeable.V)
        self.assertGreater(knowledgeable.C, novice.C)
        self.assertGreater(assess(.50, .34).V, assess(.50, .68).V)

    def test_weak_support_discount_fades_without_jumping_at_its_limit(self):
        from odi.EVC.schema import AudienceState, MtDtEvaluation, SmartStartOptions
        from odi.EVC.state_engine import compute_study_speech_delta, initialize_audiences, update_audience_state

        assessment = MtDtEvaluation.model_validate({
            'move': 'Results', 'segment_note': 'test', 'short_reason': 'evidence_transparency:transparent',
            'content': dict(organization=0, supporting_material=0, central_message=0, cer_validity=0),
            'delivery': dict(language_clarity=0, vocal_delivery=0, gaze_delivery=0, slide_speech_alignment=0),
            'missing_inputs': [],
        })
        metrics = SimpleNamespace(avg_confidence=.92, word_count=12)
        delta = compute_study_speech_delta(assessment, metrics).common
        agent = initialize_audiences(SmartStartOptions(presentation_title='Evidence', audience_count=10), 18)[0]
        agent.state = AudienceState(E=0, V=0, C=0)
        agent.profile = agent.profile.model_copy(update={'critical_bias': .70})

        def evaluate(content_evidence):
            return update_audience_state(agent, delta, .5, .5, study_population=True,
                                         speech_duration_s=3., content_valence=content_evidence)[0].V

        below, at, above = (evaluate(score) for score in (.3799, .38, .3801))
        self.assertLess(below, at)
        self.assertLess(at, above)
        self.assertLess(above - below, .001)

    def test_a_short_explicit_verdict_moves_valence_and_preserves_personal_standards(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import STUDY_MEDIAN_CRITICAL_BIAS, initialize_audiences, update_audience_state

        zero = AudienceState(E=0., V=0., C=0.)
        default = initialize_audiences(SmartStartOptions(presentation_title='Evidence', audience_count=10), 18)[0]
        neutral = default.model_copy(update={'state': zero,
            'profile': default.profile.model_copy(update={'critical_bias': STUDY_MEDIAN_CRITICAL_BIAS})})
        short_verdicts = []
        for verdict in (.60, -.60):
            short, _ = update_audience_state(neutral, zero, .5, .5, study_population=True,
                                              speech_duration_s=1.2, content_valence=verdict)
            normal, _ = update_audience_state(neutral, zero, .5, .5, study_population=True,
                                               speech_duration_s=2.5, content_valence=verdict)
            self.assertLess(abs(short.V), abs(normal.V))
            self.assertGreater(short.V * verdict, 0.)
            short_verdicts.append(short.V)
        self.assertAlmostEqual(short_verdicts[0], -short_verdicts[1])

    def test_clear_counterevidence_reaches_strong_motion_without_overshoot(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Review', audience_count=10), 18)[0]
        agent.profile = agent.profile.model_copy(update={'critical_bias': .50})

        def observe(prior, content_valence, duration=1.2):
            agent.state = AudienceState(E=.20, V=prior, C=.15)
            return update_audience_state(agent, AudienceState(E=.37, V=content_valence, C=0),
                                         .5, .5, study_population=True, speech_duration_s=duration,
                                         content_valence=content_valence)[0].V

        self.assertGreater(observe(0, -.44), -.34)
        self.assertGreater(observe(0, -.80), -.34)
        self.assertLess(observe(0, -.80, 2.4), -.45)
        self.assertGreater(observe(.20, -.80), observe(0, -.80))

    def test_scored_weak_effect_is_a_validation_gap_and_a_hope_is_not(self):
        from note_taking import install_recording_evidence
        from odi.EVC.schema import MtDtEvaluation, SegmentContext, SpeechMetrics, SpeechTextResult
        from odi.EVC.state_engine import compute_study_speech_delta

        evaluation = MtDtEvaluation.model_validate({
            'move': 'Rationale', 'segment_note': 'short close',
            'short_reason': 'recording_cue:key_claim|speech_point:understood|proposal_review:expected_effect',
            'content': dict(organization=0, supporting_material=0, central_message=.2, cer_validity=-.28),
            'delivery': dict(language_clarity=.4, vocal_delivery=.4, gaze_delivery=0, slide_speech_alignment=0),
            'confidence': .23, 'missing_inputs': ['supporting_material'],
        })
        metrics = SpeechMetrics(duration_s=1.2, word_count=2, speech_rate_wps=1.67,
            pause_count=0, pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.93,
            vocal_delivery_score=.5)

        for case, pos, prior, assessment, allowed in (
            ('completed effect', 'utterance_boundary', ('상상력을 향상시킬',), evaluation, True),
            ('expressed hope', 'utterance_boundary', ('상상력이 향상되기를 기대하고',), evaluation, False),
            ('unfinished', 'during_speech', ('상상력을 향상시킬',), evaluation, False),
            ('no negative score', 'utterance_boundary', (), evaluation.model_copy(
                update={'missing_inputs': ['supporting_material', 'cer_validity']}), False),
        ):
            with self.subTest(case=case):
                async def evaluate(**kwargs):
                    return assessment, metrics, []
                pipeline = SimpleNamespace(evaluate_presentation_segment=evaluate)
                install_recording_evidence(pipeline, use_scored_points=True)
                _, tagged, _ = asyncio.run(pipeline.evaluate_presentation_segment(
                    stt_result=SpeechTextResult(transcript='수 있습니다.'),
                    context=SegmentContext(client_time_s=34., utterance_position=pos), segment_notes=prior))
                self.assertEqual(tagged.validation_gap, allowed)
                self.assertEqual(tagged.scored_verdict, '')
                if allowed:
                    self.assertAlmostEqual(compute_study_speech_delta(assessment, tagged).content.V, -.45)

    def test_supported_evidence_can_earn_an_approval_without_an_explicit_approval_label(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        options = SmartStartOptions(presentation_title='Evidence', audience_count=10)
        for relation, allowed in (('grounded', True), ('limited', False), ('unsupported', False)):
            with self.subTest(relation=relation):
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 17), 17, .5, .5)
                listener = next(iter(scheduler.listeners.values()))
                listener.agent.state = AudienceState(E=.35, V=.20, C=.25)
                metrics = SimpleNamespace(scored_verdict='', supported_point=True, avg_confidence=.91,
                                          argument_relation=relation, speech_point='understood')
                context = SegmentContext(client_time_s=26., utterance_position='utterance_boundary')
                current = Evidence(1, AudienceState(E=0., V=0., C=0.), context, metrics, '', is_quiet=False)
                scheduler.last_publish_step = 1
                decision, commands, trace = scheduler._add_scored_approval(listener, current, 26.1,
                                                                             (SimpleNamespace(), [], SimpleNamespace()))
                self.assertEqual(any(c.selected_variation_id == 'FX_06.faint_smile' for c in commands), allowed)

    def test_pen_review_only_uses_an_active_writer_on_unresolved_evidence(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        options = SmartStartOptions(presentation_title='Evidence comparison', audience_count=10)
        scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 17), 17, .5, .5)
        writer = next(item for item in scheduler.listeners.values() if not item.agent.profile.has_laptop)
        writer.agent.state = AudienceState(E=.3, V=.1, C=.3)
        writer.action = 'ACT_09'
        writer.action_until = 29.
        writer.agent.cooldowns['ACT_09'] = 22.
        scheduler.last_publish_step = 12
        context = SegmentContext(client_time_s=24., current_slide_index=2, utterance_position='utterance_boundary')
        metrics = SimpleNamespace(recording_intelligible=True, understood_point=True)
        point = Evidence(12, AudienceState(E=0., V=0., C=0.), context, metrics, 'Comparison of groups')

        def select():
            trace = SimpleNamespace(trigger_threshold={})
            return scheduler._add_slide_attention(writer, point, 24.2, (SimpleNamespace(), [], trace))

        self.assertFalse(select()[1])
        metrics.basis_review = 'mechanism_to_outcome'
        self.assertEqual(scheduler._pen_comparison_basis(point, 24.2), 'mechanism_to_outcome')
        self.assertIs(scheduler._preferred_content_listener(point), writer)
        metrics.basis_review = ''
        metrics.recording_slide_basis = 'displayed_measurement'
        for flag in ('semantic_confusion', 'supported_point'):
            setattr(metrics, flag, True)
            self.assertFalse(scheduler._pen_comparison_basis(point, 24.2))
            setattr(metrics, flag, False)
        metrics.scored_verdict = 'doubt'
        self.assertFalse(select()[1])
        metrics.scored_verdict = ''
        writer.action = ''
        self.assertFalse(select()[1])
        writer.action = 'ACT_09'
        self.assertIs(scheduler._preferred_content_listener(point), writer)
        _, commands, trace = select()
        self.assertEqual([(c.agent_id, c.layer, c.selected_variation_id, c.duration) for c in commands],
                         [(writer.agent.agent_id, 'Body', server.PEN_EVIDENCE_REVIEW, 7.4)])
        self.assertEqual(trace.selected_valence, 'reserved')
        self.assertEqual(trace.trigger_threshold['evidence_slide_index'], 2)
        self.assertFalse(select()[1])

    def test_reserved_listener_only_concludes_on_matching_fresh_evidence(self):
        from odi.EVC import pipeline
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences
        from live_reserved_evaluation import _remember_open_appraisal

        options = SmartStartOptions(presentation_title='Open claim', audience_count=10)
        for position, doubt, expected in (
            ('utterance_boundary', False, [('Body', 'RX_11.approving_nod'), ('Face', 'FX_06.faint_smile')]),
            ('during_speech', True, [('Body', 'RX_06.small_head_shake'), ('Face', 'FX_11.corner_doubt')]),
        ):
            with self.subTest(position=position):
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
                listener = next(iter(scheduler.listeners.values()))
                listener.agent.state = AudienceState(E=-.30, V=.05, C=.5)
                _remember_open_appraisal(scheduler, SimpleNamespace(step=12,
                    metrics=SimpleNamespace(critical_speech_anchor='claim-12')), listener.agent, 51.)
                appraisal = scheduler.pending_critical_appraisals[listener.agent.agent_id]
                context = SegmentContext(client_time_s=57.5, utterance_position=position)
                metrics = SimpleNamespace(scored_verdict='doubt' if doubt else 'approval',
                    separate_response=doubt, clarification_appraisal=doubt,
                    support_followup_anchor='' if doubt else 'claim-12',
                    challenge_followup_anchor='claim-12' if doubt else '')
                update = SimpleNamespace(step=16, context=context, is_quiet=False, metrics=metrics)
                scheduler.last_publish_step = 16
                self.assertFalse(scheduler._can_acknowledge_appraisal(listener, update, 61.1, appraisal))
                other_anchor = (*appraisal[:2], 'different-claim', True)
                self.assertFalse(scheduler._can_acknowledge_appraisal(listener, update, 57.7, other_anchor))
                self.assertTrue(scheduler._can_acknowledge_appraisal(listener, update, 57.7, appraisal))
                trace = SimpleNamespace(evidence_steps=[16])
                if doubt:
                    metrics.clarification_appraisal = False
                    blocked = (SimpleNamespace(), [], trace)
                    self.assertIs(scheduler._add_critical_followup(listener, update, 57.7, appraisal, blocked), blocked)
                    metrics.clarification_appraisal = True
                _, commands, trace = scheduler._add_critical_followup(listener, update, 57.7, appraisal,
                    (SimpleNamespace(), [], trace))
                self.assertEqual([(c.layer, c.selected_variation_id) for c in commands if c.layer != 'GazeHead'], expected)
                self.assertEqual({c.agent_id for c in commands}, {listener.agent.agent_id})
                self.assertEqual(trace.evidence_steps, [12, 16])
                self.assertNotIn(listener.agent.agent_id, scheduler.pending_critical_appraisals)

    def test_clear_comprehension_difficulty_gets_a_separate_face_and_tilt(self):
        from uuid import uuid4
        from odi.EVC import pipeline
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, UnityCommand
        from odi.EVC.state_engine import initialize_audiences

        options = SmartStartOptions(presentation_title='Comprehension', audience_count=10)
        for fast, clarity, effort, expected in (
            (False, -.17, True, True), (False, .17, True, False), (False, -.17, False, False),
            (True, -.17, False, True), (True, .17, False, False),
        ):
            with self.subTest(fast=fast, clarity=clarity, effort=effort):
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
                listener = next(iter(scheduler.listeners.values()))
                listener.agent.state = AudienceState(E=.17, V=.0, C=clarity)
                scheduler.last_publish_step = 1
                evidence = SimpleNamespace(step=1, is_quiet=False, metrics=SimpleNamespace(comprehension_effort=effort),
                    context=SegmentContext(client_time_s=36., utterance_position='during_speech'))
                layer = 'Body' if fast else 'Face'
                variant = 'head_tilt_recheck' if fast else 'trying_to_understand'
                trigger = 'sustained_fast_speech' if fast else 'working_through_explanation'
                original = UnityCommand(agent_id=listener.agent.agent_id, start_time=36., layer=layer,
                    action_id=f'{layer.lower()}.{variant}', selected_behavior_id='CT_05',
                    selected_variation_id=f'CT_05.{variant}', sync_group=uuid4(),
                    priority=50, duration=2., intensity=.70, blend_mode='override' if fast else 'additive')
                _, commands, _ = scheduler._apply_authored_appraisal(listener, evidence, 36.,
                    (SimpleNamespace(), [original], SimpleNamespace(intended_trigger=trigger)))
                expected_commands = [('Body', 'RX_15.puzzled_tilt')] if fast or expected else [(layer, f'CT_05.{variant}')]
                if expected:
                    expected_commands.append(('Face', 'FX_14.puzzled_frown'))
                    self.assertEqual([c.intensity for c in commands], [1., 1.])
                    self.assertLess(commands[1].start_time, commands[0].start_time)
                self.assertEqual([(c.layer, c.selected_variation_id) for c in commands], expected_commands)

    def test_prior_doubt_does_not_trigger_a_verdict_on_the_next_neutral_point(self):
        from odi.EVC import pipeline
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        options = SmartStartOptions(presentation_title='Next evidence', audience_count=10)
        scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
        listener = next(iter(scheduler.listeners.values()))
        listener.agent.state = AudienceState(E=.5, V=-.4, C=.5)
        metrics = SimpleNamespace(recording_intelligible=True, assessable_speech=True, understood_point=True)
        evidence = SimpleNamespace(step=4, metrics=metrics, is_quiet=False,
            context=SegmentContext(client_time_s=42, utterance_position='utterance_boundary'))
        scheduler.last_publish_step = evidence.step
        result = (SimpleNamespace(previous_state=listener.agent.state), [], SimpleNamespace())
        self.assertIs(scheduler._add_critical_appraisal(listener, evidence, 42.2, result), result)
