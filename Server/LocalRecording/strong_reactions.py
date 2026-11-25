"""Promote evidence-backed study reactions to the authored, expressive variants."""

from uuid import uuid4

from odi.EVC.schema import BehaviorChoice, UnityCommand
from study_appraisal import clear_rebuttal, supported_evidence


DISAGREE = 'RX_19.firm_disagree'
SKEPTICAL = 'RX_20.skeptical_really'
REALIZATION = 'RX_21.oh_i_see'
AGREE = 'RX_22.bright_agree'
CHUCKLE = 'RX_23.amused_chuckle'
SLOW_SHAKE = 'RX_24.slow_head_shake'
SCOWL = 'FX_15.disagree_scowl'
RECOGNITION = 'FX_16.oh_to_smile'
GRIN = 'FX_17.amused_grin'
IMPRESSED = 'FX_18.impressed_not_bad'
SIDELONG_DOUBT = 'FX_19.sidelong_doubt'
NOTE_DOUBT = 'RX_26.note_doubt'
TYPING_DOUBT = 'RX_27.typing_doubt'
HESITANT = 'RX_28.not_sure_wobble'
INTERESTED = 'RX_29.interested_lean_in'
DISAPPOINTED = 'RX_30.disappointed_sigh'
RECORDING_DOUBT = {'ACT_09': NOTE_DOUBT, 'ACT_01': TYPING_DOUBT}
BODY_SECONDS = {DISAGREE: 5.8, SKEPTICAL: 5.8, REALIZATION: 5.8, AGREE: 5.4, CHUCKLE: 6.0, SLOW_SHAKE: 6.6,
                NOTE_DOUBT: 7., TYPING_DOUBT: 6.6, HESITANT: 5.8, INTERESTED: 6.6, DISAPPOINTED: 6.8}
RECORDING = {'ACT_01', 'ACT_09', 'RX_01', 'RX_02', 'RX_07', 'RX_08', 'RX_13', 'RX_14', 'RX_25'}
REVIEW_TRIGGERS = {'semantic_confusion', 'working_through_explanation', 'reserved_evaluation',
                   'understanding_check_explanation', 'sustained_fast_speech'}
# Headset sessions (2026-11-23): a verdict reached mid-sentence was dropped unless the very next capture was a
# sentence end, which happened once in nine. Hold it for the sentence end; if the speaker keeps going, show it.
PENDING_BOUNDARY_SECONDS = 3.0
PENDING_MAX_SECONDS = 5.0
SECONDARY_REACTION_MAX_DELAY = 1.8
SECONDARY_REACTION_LEAD = .10
# The room answers a verdict together, and unrelated fidgets stay out of the way while it does.
FOCUS_SECONDS = 3.0
VERDICT_TRIGGERS = {'speech_point_approval', 'critical_content', 'logical_contradiction',
                    'support_followup_acknowledged', 'support_followup_doubted'}
UNRELATED_BODIES = {'ACT_03', 'ACT_04', 'ACT_05', 'ACT_06', 'ACT_07', 'ACT_08', 'ACT_12'}
MILD_DOUBT = 'RX_17.lean_back_doubt'
MILD_APPROVAL = 'RX_11.approving_nod'
MILD_SECONDS = {MILD_DOUBT: 6.4, MILD_APPROVAL: 4.6}
PEER_FROWN = 'FX_14.puzzled_frown'
PEER_SMILE = 'FX_06.faint_smile'
PEER_SCRUTINY = 'FX_08.brow_knit_focus'
FACE_SECONDS = {PEER_SMILE: 2.4, PEER_FROWN: 2.8, PEER_SCRUTINY: 3.0}
VERDICT_RESPONSE_MAX_AGE = 2.5
# An ordinary accepting nod (RX_11/RX_12/EM_01/AL_01 from the scheduler) used to be one listener alone while a doubt
# brought four or five: in five replayed talks approval was barely visible. Let the room answer it as well.
ORDINARY_APPROVALS = {'RX_11', 'RX_12', 'RX_13', 'RX_14', 'EM_01', 'AL_01'}
# Cold or skeptical looks picked from a listener's standing mood, not from the sentence just heard. In a criticised
# replayed talk thirteen of them came in clusters of four or five within 2 s, which reads as hostility rather than
# a judgement of what was said. Keep a few, spread out.
MOOD_LOOKS = {'EM_05', 'CT_06'}
MOOD_TRIGGERS = {'during_speech', 'utterance_boundary', 'silence_or_pause'}
MOOD_LOOK_WINDOW = 20.0
MOOD_LOOK_LIMIT = 2


class StrongReactions:
    def __init__(self):
        self.reviews = {}
        self.last_variant = {}
        self.last_strong = {}
        self.busy_bodies = {}
        self.pending_approval = {}
        self.pending_doubt = {}
        self.mood_looks = []
        self.echo_step = -1
        self.focus_until = float('-inf')
        self.last_face_step = {}
        self.alternate = set()
        self.last_humor_step = -1
        self.last_humor = float('-inf')
        self.last_slow_shake = float('-inf')
        self.last_disappointment = float('-inf')
        self.last_secondary_step = -1
        self.last_disagreement_step = -1
        self.last_recording_doubt_step = -1

    @staticmethod
    def recording(listener, now):
        return listener.action in RECORDING and listener.action_until > now

    def available(self, member, variant, now):
        key = member.agent.agent_id
        return (now - self.last_variant.get((key, variant), float('-inf')) >= 40 and
                now - self.last_strong.get(key, float('-inf')) >= 15)

    def command(self, member, variant, at, *, intensity=1.):
        body = variant in BODY_SECONDS or variant in MILD_SECONDS
        behavior, action = variant.split('.', 1)
        key = member.agent.agent_id
        duration = BODY_SECONDS.get(variant) or MILD_SECONDS.get(variant) or FACE_SECONDS.get(variant, 3.4)
        self.last_variant[key, variant] = self.last_strong[key] = at
        if body:
            member.action, member.action_until = behavior, at + duration
            member.agent.last_body_command_time = at
            self.busy_bodies[key] = at + duration
        return UnityCommand(agent_id=key, start_time=at, layer='Body' if body else 'Face',
            action_id=('body.' if body else 'face.') + action, duration=duration,
            selected_variation_id=variant, selected_behavior_id=behavior, sync_group=uuid4(),
            priority=70, intensity=intensity, blend_mode='override' if body else 'additive')

    def body_available(self, member, variant, now, was_recording=False, *, recording_review=False):
        return ((recording_review or not was_recording and not self.recording(member, now)) and
                self.available(member, variant, now) and
                sum(until > now for until in self.busy_bodies.values()) < 2)

    def secondary_reaction(self, listener, metrics, now):
        state = listener.agent.state
        relation = getattr(metrics, 'argument_relation', '')
        strength = getattr(metrics, 'argument_strength', None)
        if (listener.agent.profile.critical_bias >= .40 and state.C >= -.12 and state.E >= -.10 and
                (relation == 'limited' or strength is not None and -.25 < strength <= -.12) and
                self.body_available(listener, HESITANT, now)):
            return HESITANT
        if (getattr(metrics, 'recording_cue', '') in ('key_claim', 'key_evidence', 'result', 'method_detail') and
                relation not in ('unsupported', 'limited') and state.V >= (.15 if now < 12. else 0.) and
                state.E >= .10 and
                state.C >= -.08 and self.body_available(listener, INTERESTED, now)):
            return INTERESTED
        return ''

    @staticmethod
    def _pending_due(pending, member, evidence, now):
        prior = pending.get(member.agent.agent_id)
        if prior is None:
            return False
        context, age = evidence.context, now - prior[2]
        if evidence.step <= prior[0] or not 0 < age <= PENDING_MAX_SECONDS:
            return False
        # Moving to the next slide closes the point as clearly as a pause does; speakers often go straight on.
        return (context.utterance_position in ('utterance_boundary', 'slide_transition') or
                context.current_slide_index != prior[1] or age >= PENDING_BOUNDARY_SECONDS)

    def approval_due(self, member, evidence, now):
        metrics = evidence.metrics
        return (self._pending_due(self.pending_approval, member, evidence, now) and member.agent.state.V > 0
                and not any(getattr(metrics, flag, False) for flag in ('critical_issue', 'semantic_confusion',
                                                                     'logical_contradiction', 'separate_response'))
                and getattr(metrics, 'scored_verdict', '') != 'doubt'
                and self.body_available(member, AGREE, now))

    def doubt_due(self, member, evidence, now):
        metrics = evidence.metrics
        return (self._pending_due(self.pending_doubt, member, evidence, now) and member.agent.state.V <= 0
                and getattr(metrics, 'scored_verdict', '') != 'approval' and not supported_evidence(metrics)
                and not any(getattr(metrics, flag, False) for flag in ('semantic_confusion', 'separate_response'))
                and self.body_available(member, SKEPTICAL, now))

    def approval_ready(self, member, evidence, now):
        # The scheduler gives the first turn to a listener with a held verdict to finish, of either kind.
        return self.approval_due(member, evidence, now) or self.doubt_due(member, evidence, now)

    def _forget_stale(self, now):
        for pending in (self.pending_approval, self.pending_doubt):
            for key in [key for key, prior in pending.items() if now - prior[2] > PENDING_MAX_SECONDS]:
                del pending[key]

    @staticmethod
    def _unrelated(command):
        behavior = command.selected_behavior_id or ''
        return command.layer == 'Body' and (behavior.startswith('DX_') or behavior in UNRELATED_BODIES)

    def apply(self, scheduler, listener, evidence, now, result, current_action):
        decision, commands, trace = result
        agent = listener.agent
        key, state, metrics, context = agent.agent_id, agent.state, evidence.metrics, evidence.context
        latest_echo = context.client_time_s + VERDICT_RESPONSE_MAX_AGE
        trigger = trace.intended_trigger
        was_recording = current_action[0] in RECORDING and current_action[1] > now
        same_actor = [c for c in commands if c.agent_id == key]
        verdict = getattr(metrics, 'scored_verdict', '')
        self._forget_stale(now)
        for pending, contradicted in (
            (self.pending_approval, verdict == 'doubt' or getattr(metrics, 'critical_issue', False)),
            (self.pending_doubt, verdict == 'approval' or supported_evidence(metrics)),
        ):
            held = pending.get(key)
            if held and evidence.step > held[0] and contradicted:
                pending.pop(key)
        if now < self.focus_until and any(self._unrelated(c) for c in same_actor):
            # A fidget right after a verdict reads as the reply to it. Let the verdict stand alone.
            listener.action, listener.action_until = current_action
            decision.core_behavior = None
            decision.no_op_reason = 'verdict_focus'
            commands = [c for c in commands if c.agent_id != key]
            trace.mapping_rule_id = [c.selected_variation_id for c in commands] or ['held_for_verdict_focus']
            return decision, commands, trace
        if (trigger in MOOD_TRIGGERS and
                any(c.layer == 'Body' and (c.selected_behavior_id or '') in MOOD_LOOKS for c in same_actor)):
            self.mood_looks = [at for at in self.mood_looks if now - at < MOOD_LOOK_WINDOW]
            if len(self.mood_looks) >= MOOD_LOOK_LIMIT:
                listener.action, listener.action_until = current_action
                decision.core_behavior = None
                decision.no_op_reason = 'mood_look_spacing'
                commands = [c for c in commands if c.agent_id != key]
                trace.mapping_rule_id = [c.selected_variation_id for c in commands] or ['mood_look_spacing']
                return decision, commands, trace
            self.mood_looks.append(now)
        if same_actor and trigger in VERDICT_TRIGGERS:
            self.focus_until = max(self.focus_until, now + FOCUS_SECONDS)
        prior = self.reviews.get(key)
        if same_actor and trigger in REVIEW_TRIGGERS and state.C <= .10:
            self.reviews[key] = (now, context.current_slide_index, state.C, evidence.step)
        recognition = getattr(metrics, 'avg_confidence', 0.)
        relation = getattr(metrics, 'argument_relation', '')
        strength = getattr(metrics, 'argument_strength', None)
        design_fit = getattr(metrics, 'design_appraisal', '') == 'good_fit'
        design_concern = getattr(metrics, 'design_appraisal', '') == 'specific_concern'
        approval = (recognition >= .75 and state.V >= -.12 and
                    (verdict == 'approval' or supported_evidence(metrics)) and
                    (relation == 'grounded' or strength is not None and strength >= .12))
        assessed_fit = recognition >= .75 and design_fit and state.V >= .19 and state.C >= .02 and state.E >= .15
        explicit_contradiction = getattr(metrics, 'logical_contradiction', False) and recognition >= .80
        rebuttal = clear_rebuttal(metrics)
        grounded_doubt = (recognition >= .75 and agent.profile.critical_bias >= .40 and
                          (getattr(metrics, 'critical_issue', False) or verdict == 'doubt' and
                           (relation == 'unsupported' or strength is not None and strength <= -.19)))
        assessed_concern = (recognition >= .75 and design_concern and agent.profile.critical_bias >= .45
                            and state.V <= -.18 and state.E >= -.08)
        unresolved_followup = (recognition >= .74 and bool(getattr(metrics, 'challenge_followup_anchor', '')) and
                               state.V <= -.22 and agent.profile.critical_bias >= .40)
        if (trigger == 'speech_point_approval' and approval and
                context.utterance_position == 'during_speech' and same_actor and
                self.body_available(listener, AGREE, now, was_recording) and AGREE not in self.alternate):
            self.pending_approval[key] = (evidence.step, context.current_slide_index, now)
            listener.action, listener.action_until = current_action
            decision.core_behavior = None
            # Keep the listener's immediate expression of agreement. Only the emphatic
            # body motion needs to wait for the end of the point.
            remaining = [c for c in commands if c.agent_id != key or c.layer != 'Body']
            trace.mapping_rule_id = [c.selected_variation_id for c in remaining] or ['strong_approval_waits_for_boundary']
            return decision, remaining, trace
        if (trigger == 'speech_point_approval' and not approval and not evidence.is_quiet and
                evidence.step != self.echo_step and not self.approval_due(listener, evidence, now) and
                any(c.layer == 'Body' and (c.selected_behavior_id or '') in ORDINARY_APPROVALS for c in same_actor)):
            # An ordinary accepting nod: the emphatic RX_22 path below is for grounded support only.
            # Keep the scheduler's choice when it already gives a peer a role in this reaction.
            echo = self.room_echo(scheduler, now, commands, negative=False,
                                  body=not any(c.agent_id != key for c in commands), latest_start=latest_echo)
            if echo:
                self.echo_step = evidence.step
                self.focus_until = max(self.focus_until, now + FOCUS_SECONDS)
                commands = [*commands, *echo]
                trace.mapping_rule_id = [c.selected_variation_id for c in commands]
                return decision, commands, trace
        design_response = (context.utterance_position == 'during_speech' and
                           (assessed_concern and trigger == 'critical_content' or
                            rebuttal and bool(same_actor) and trigger in ('logical_contradiction', 'critical_content') or
                            assessed_fit and trigger in ('key_evidence', 'speech_point_approval')))
        if (evidence.is_quiet or evidence.step != scheduler.last_publish_step or
                not 0 <= now - context.client_time_s <= VERDICT_RESPONSE_MAX_AGE):
            return result
        applies_pending = self.approval_due(listener, evidence, now)
        applies_doubt = not applies_pending and self.doubt_due(listener, evidence, now)
        if (context.utterance_position != 'utterance_boundary' and not design_response and
                not (applies_pending or applies_doubt)):
            if (trigger in ('critical_content', 'support_followup_doubted', 'logical_contradiction') and same_actor and
                    (grounded_doubt or explicit_contradiction) and key not in self.pending_doubt and
                    self.body_available(listener, SKEPTICAL, now, was_recording)):
                # The look that is already playing answers at once. The authored body waits for the sentence end.
                self.pending_doubt[key] = (evidence.step, context.current_slide_index, now)
            return result

        if getattr(metrics, 'deliberate_humor', False):
            if evidence.step <= self.last_humor_step or now - self.last_humor < 12:
                return result
            self.last_humor_step, self.last_humor = evidence.step, now
            return self.humor(scheduler, now, result)

        if applies_pending:
            pending_step, _, _ = self.pending_approval.pop(key)
            trigger = 'speech_point_approval'
        if applies_doubt:
            self.pending_doubt.pop(key)
            trigger, grounded_doubt = 'critical_content', True
        if not same_actor:
            if not (was_recording or applies_pending or applies_doubt):
                return result
            if getattr(metrics, 'logical_contradiction', False):
                trigger = 'logical_contradiction'
            elif grounded_doubt or state.V <= -.12 and any(getattr(metrics, tag, False) for tag in ('critical_issue', 'validation_gap', 'critical_content')):
                trigger = 'critical_content'
            elif approval or applies_pending:
                trigger = 'speech_point_approval'
        if assessed_fit and trigger == 'key_evidence' and was_recording:
            trigger = 'speech_point_approval'
        strong, face = '', ''
        negative_event = trigger in ('logical_contradiction', 'critical_content', 'support_followup_doubted')
        if (trigger == 'logical_contradiction' and (explicit_contradiction or state.V <= -.34) or
                trigger in ('critical_content', 'support_followup_doubted') and
                (grounded_doubt and state.V <= -.34 or rebuttal and state.V <= -.26)):
            strong, face = DISAGREE, SCOWL
        elif (trigger in ('critical_content', 'support_followup_doubted') and
                (grounded_doubt or assessed_concern or state.V <= -.20 and getattr(metrics, 'validation_gap', False) or
                 trigger == 'support_followup_doubted' and unresolved_followup)):
            strong, face = SKEPTICAL, SCOWL
        elif trigger in ('speech_point_approval', 'support_followup_acknowledged'):
            if (prior and prior[3] < evidence.step and
                    (prior[1] == context.current_slide_index or
                     context.current_slide_index == prior[1] + 1 and trigger == 'support_followup_acknowledged' and
                     bool(getattr(metrics, 'support_followup_anchor', ''))) and
                    0 < now - prior[0] <= 16 and (trace.selected_valence == 'positive' or assessed_fit) and
                    (state.C >= -.05 or state.C - prior[2] >= .10) and
                    (getattr(metrics, 'supported_point', False) or verdict == 'approval' or assessed_fit)):
                strong, face = REALIZATION, RECOGNITION
            elif approval or applies_pending or assessed_fit:
                strong, face = AGREE, RECOGNITION
        if not strong and not (negative_event and same_actor):
            if (now + SECONDARY_REACTION_LEAD <= context.client_time_s + SECONDARY_REACTION_MAX_DELAY and
                    evidence.step > self.last_secondary_step and same_actor and current_action[1] <= now and
                    not any(c.layer == 'Body' and (c.selected_behavior_id in RECORDING or
                            c.selected_behavior_id == 'ACT_02' or c.selected_variation_id in (HESITANT, 'RX_15.puzzled_tilt'))
                            for c in same_actor) and
                    getattr(metrics, 'understood_point', False) and not verdict and
                    not any(getattr(metrics, flag, False) for flag in ('separate_response', 'critical_issue',
                                                                       'semantic_confusion', 'logical_contradiction'))):
                secondary = self.secondary_reaction(listener, metrics, now)
                if secondary:
                    motion = self.command(listener, secondary, now + SECONDARY_REACTION_LEAD)
                    self.last_secondary_step = evidence.step
                    decision.core_behavior = BehaviorChoice(behavior_id=motion.selected_behavior_id,
                        variation_id=secondary, probability=1.)
                    decision.no_op_reason = None
                    trace.intended_trigger = 'reserved_evaluation' if secondary == HESITANT else 'considering_key_point'
                    commands = [motion, *(c for c in commands if c.agent_id != key)]
                    trace.mapping_rule_id = [c.selected_variation_id for c in commands]
                    return decision, commands, trace
            return result

        variant = strong
        recording_variant = RECORDING_DOUBT.get(current_action[0]) if was_recording and negative_event else None
        if strong == DISAGREE:
            if evidence.step == self.last_disagreement_step or now < self.last_slow_shake + BODY_SECONDS[SLOW_SHAKE]:
                variant = ''
            elif (state.V <= -.45 and rebuttal and
                  now - self.last_slow_shake >= 90 and
                  self.body_available(listener, SLOW_SHAKE, now, was_recording)):
                variant = strong = SLOW_SHAKE
        if recording_variant and variant and self.body_available(listener, recording_variant, now, recording_review=True):
            variant = recording_variant
        elif (variant in (SKEPTICAL, DISAGREE) and trigger == 'support_followup_doubted' and (state.V <= -.34 or unresolved_followup)
              and now - self.last_disappointment >= 90 and self.body_available(listener, DISAPPOINTED, now, was_recording)):
            variant = DISAPPOINTED
        elif variant and not self.body_available(listener, variant, now, was_recording):
            variant = face if (was_recording and self.available(listener, face, now) and
                               self.last_face_step.get(face) != evidence.step) else ''
        elif strong == SKEPTICAL and strong not in self.alternate and any(
                command.selected_variation_id == 'RX_17.lean_back_doubt' for command in same_actor):
            # Let the existing mild doubt lead. Alternate in the stronger authored variant next.
            self.alternate.add(strong)
            variant = ''
        elif strong == SKEPTICAL:
            self.alternate.discard(strong)
        elif strong in self.alternate:
            self.alternate.remove(strong)
            variant = ''
        elif strong == AGREE:
            self.alternate.add(strong)
        if variant:
            motion = self.command(listener, variant, now + .10)
            if variant == recording_variant:
                listener.action, listener.action_until = current_action[0], max(current_action[1], listener.action_until)
            if variant == DISAPPOINTED:
                self.last_disappointment = now
            if variant in (DISAGREE, SLOW_SHAKE):
                self.last_disagreement_step = evidence.step
            if variant == SLOW_SHAKE:
                self.last_slow_shake = motion.start_time
                commands = [c for c in commands if c.selected_variation_id != DISAGREE]
            commands = [motion, *(c for c in commands if c.agent_id != key)]
            if variant in BODY_SECONDS:
                decision.core_behavior = BehaviorChoice(behavior_id=motion.selected_behavior_id,
                    variation_id=variant, probability=1.)
                if applies_pending:
                    trace.input_feature_code = 'scored_approval_at_boundary'
                    trace.selected_valence = 'positive'
                    if pending_step not in trace.evidence_steps:
                        trace.evidence_steps.insert(0, pending_step)
            elif was_recording:
                decision.core_behavior = None
                listener.action, listener.action_until = current_action
                self.last_face_step[variant] = evidence.step
            decision.no_op_reason = None
            if variant == REALIZATION:
                self.reviews.pop(key, None)

        peer_added = False
        if variant in BODY_SECONDS or negative_event and same_actor and same_actor[0].layer == 'Body':
            if negative_event:
                face = SCOWL
            occupied = {c.agent_id for c in commands}
            if (negative_event and (grounded_doubt or explicit_contradiction or rebuttal) and variant != SLOW_SHAKE and
                    evidence.step != self.last_recording_doubt_step and now + .45 <= latest_echo and
                    sum(c.layer == 'Body' for c in commands) < 2):
                recorder = next((m for m in scheduler.listeners.values() if m.agent.agent_id not in occupied and
                    m.action in RECORDING_DOUBT and m.action_until > now + 1.5 and m.agent.profile.critical_bias >= .42 and
                    m.agent.state.E >= -.07 and m.agent.state.V <= .04 and
                    now - m.agent.cooldowns.get(m.action, now) >= 1.25 and
                    self.body_available(m, RECORDING_DOUBT[m.action], now, recording_review=True)), None)
                if recorder is not None:
                    action, original_end = recorder.action, recorder.action_until
                    commands.append(self.command(recorder, RECORDING_DOUBT[action], now + .45))
                    recorder.action, recorder.action_until = action, max(original_end, recorder.action_until)
                    occupied.add(recorder.agent.agent_id)
                    self.last_recording_doubt_step = evidence.step
                    peer_added = True
            peer = min((m for m in scheduler.listeners.values() if m.agent.agent_id not in occupied and
                        m.agent.state.E >= -.10 and self.available(m, face, now) and
                        (m.agent.state.V <= -.12 if face == SCOWL else m.agent.state.C >= .05)),
                       key=lambda m: (not self.recording(m, now), m.next_at), default=None)
            first_echo = self.last_face_step.get(face) != evidence.step
            if peer is not None and first_echo and now + .37 <= latest_echo:
                commands.append(self.command(peer, face, now + .37))
                self.last_face_step[face] = evidence.step
                peer_added = True
            if first_echo and variant in BODY_SECONDS and self.echo_step != evidence.step:
                # The slow head shake is the room's strongest objection and stays the only body.
                commands.extend(self.room_echo(scheduler, now, commands, negative=face == SCOWL,
                                               body=variant != SLOW_SHAKE, latest_start=latest_echo))
                # Lets the scheduler keep these replies a beat apart instead of spacing them as separate events.
                self.echo_step = evidence.step
                self.last_face_step[face] = evidence.step
        if variant or peer_added:
            self.focus_until = max(self.focus_until, now + FOCUS_SECONDS)
            trace.intended_trigger = trigger
            trace.mapping_rule_id = [c.selected_variation_id for c in commands]
        if variant:
            scheduler.last_evaluation_end = max(scheduler.last_evaluation_end, now + BODY_SECONDS.get(variant, 3.4))
        return decision, commands, trace

    @staticmethod
    def echo_face_variants(member, negative):
        profile, state = member.agent.profile, member.agent.state
        if negative:
            if profile.critical_bias >= .46:
                return SIDELONG_DOUBT, PEER_SCRUTINY, PEER_FROWN
            return PEER_FROWN, PEER_SCRUTINY
        if profile.expressivity >= .50 and state.V >= .02:
            return IMPRESSED, PEER_SMILE
        return (PEER_SMILE,)

    def room_echo(self, scheduler, now, commands, *, negative, body=True, latest_start=float('inf')):
        """Layer individual responses to the same verdict, with room for shared assent."""
        occupied = {c.agent_id for c in commands}
        used = {c.selected_variation_id for c in commands}
        others = sorted((m for m in scheduler.listeners.values() if m.agent.agent_id not in occupied and
                         m.agent.state.E >= -.10 and (m.agent.state.V <= .04 if negative else m.agent.state.V >= -.04)),
                        key=lambda m: (self.last_strong.get(m.agent.agent_id, float('-inf')),
                                       -m.agent.profile.responsiveness, -m.agent.state.E, m.next_at))
        extra = []
        body_count = sum(c.layer == 'Body' and not (c.selected_behavior_id or '').startswith('BL_') for c in commands)
        if body and body_count < 2:
            for member in others:
                profile, state = member.agent.profile, member.agent.state
                at = now + .43 + .30 * (1 - profile.responsiveness)
                if at > latest_start or member.action_until > now or (negative and profile.critical_bias < .40):
                    continue
                # A tentative reviewer wavers; a more convinced one leans back. Supporters can nod together.
                variant = MILD_APPROVAL
                if negative:
                    variant = HESITANT if state.V > -.20 and state.C >= -.10 else MILD_DOUBT
                if not self.body_available(member, variant, now):
                    continue
                # The point already passed the room's approval gate. A thoughtful peer can assent mildly
                # while still weighing the evidence, provided they followed it and are not opposed.
                focused = (not negative and profile.critical_bias >= .48 and state.V >= -.025 and
                           state.C >= 0. and self.available(member, PEER_SCRUTINY, now))
                nod = self.command(member, variant, at, intensity=.74 + .32 * profile.expressivity)
                extra.append(nod)
                if focused:
                    # Worn with the nod, the knitted brow signals concentrated assent.
                    expression = self.command(member, PEER_SCRUTINY, at, intensity=.60 + .22 * profile.expressivity)
                    extra.append(expression.model_copy(update={'action_id': 'face.focused_assent',
                        'duration': 2.1, 'sync_group': nod.sync_group, 'priority': nod.priority - 1}))
                occupied.add(member.agent.agent_id)
                break
        faces = 0
        for member in others:
            if member.agent.agent_id in occupied:
                continue
            profile = member.agent.profile
            at = now + .57 + .17 * (1 - profile.responsiveness) + .22 * faces
            if at > latest_start:
                continue
            variants = self.echo_face_variants(member, negative)
            if negative:
                variants = sorted(variants, key=used.__contains__)
            for variant in variants:
                if self.available(member, variant, now):
                    extra.append(self.command(member, variant, at, intensity=.70 + .42 * profile.expressivity))
                    used.add(variant)
                    faces += 1
                    break
            if faces == 2:
                break
        return extra

    def humor(self, scheduler, now, result):
        decision, existing, trace = result
        if existing:
            return result
        candidates = sorted((m for m in scheduler.listeners.values() if m.agent.state.E >= .18),
                            key=lambda m: (-m.agent.state.E, m.next_at))
        commands = []
        for member in candidates:
            if member.action_until <= now and self.body_available(member, CHUCKLE, now):
                commands.append(self.command(member, CHUCKLE, now + .12 + .42 * len(commands)))
            if len(commands) == 2:
                break
        body_members = {c.agent_id for c in commands}
        faces = [m for m in candidates if m.agent.agent_id not in body_members and self.available(m, GRIN, now)][:2]
        commands.extend(self.command(member, GRIN, now + .30 + .18 * index) for index, member in enumerate(faces))
        if commands:
            trace.intended_trigger = 'deliberate_humor'
            trace.mapping_rule_id = [c.selected_variation_id for c in commands]
            trace.selected_valence = 'positive'
            decision.no_op_reason = None
        return decision, commands, trace
