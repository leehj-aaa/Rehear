import sys
APPLY = len(sys.argv) > 1 and sys.argv[1] == 'apply'
p=r"D:\Github\ReHear\Assets\02_Scripts\AudienceAnimationPlayer.cs"
raw=open(p,"rb").read(); crlf=b"\r\n" in raw; s=raw.decode("utf8")
if crlf: s=s.replace("\r\n","\n")
def rep(old,new,count=1):
    global s
    assert s.count(old)>=1, old[:70]
    assert count==0 or s.count(old)==count, (s.count(old), old[:70])
    s=s.replace(old,new)
# 1. FX_13
rep('''    private const string GlanceBlinkFace = "FX_12.glance_blink";
''','''    private const string GlanceBlinkFace = "FX_12.glance_blink";
    private const string AbsorbedFocusFace = "FX_13.absorbed_focus";
''')
rep('''        BrowFlashFace or FaintSmileFace or ThinkingPurseFace or FocusedBrowFace or AssessingSquintFace or CornerDoubtFace;
''','''        BrowFlashFace or FaintSmileFace or ThinkingPurseFace or FocusedBrowFace or AssessingSquintFace or CornerDoubtFace or
        AbsorbedFocusFace;
''')
rep('''        bool microExpression = authoredFace is BrowFlashFace or FaintSmileFace or ThinkingPurseFace or FocusedBrowFace or
            AssessingSquintFace or LipRollFace or CornerDoubtFace or GlanceBlinkFace;''','''        bool microExpression = authoredFace is BrowFlashFace or FaintSmileFace or ThinkingPurseFace or FocusedBrowFace or
            AssessingSquintFace or LipRollFace or CornerDoubtFace or GlanceBlinkFace or AbsorbedFocusFace;''')
rep('''                CornerDoubtFace => MildDoubtFace,
                ProposalScrutinyFaceAction => ProposalScrutinyFace,''','''                CornerDoubtFace => MildDoubtFace,
                AbsorbedFocusFace => AbsorbedFace,
                ProposalScrutinyFaceAction => ProposalScrutinyFace,''')
rep('''    private static readonly AudienceAnimationCatalog.FaceCurve[] ReviewReleaseFace =''','''    // Serious interest (FX_13) until the catalog holds its authored curves: eyes a little wider, brows drawn
    // together with the inner ends up, lips closed. No smile and no squint.
    private static readonly AudienceAnimationCatalog.FaceCurve[] AbsorbedFace =
        { ReviewHold("eyeWideLeft", 17f), ReviewHold("eyeWideRight", 15f), ReviewHold("browInnerUp", 20f),
          ReviewHold("browDownLeft", 16f), ReviewHold("browDownRight", 12f),
          ReviewHold("mouthPressLeft", 13f), ReviewHold("mouthPressRight", 11f) };
    private static readonly AudienceAnimationCatalog.FaceCurve[] ReviewReleaseFace =''')
# 2. serious resting face steps back under a smile that arrives on the face alone
rep('''        float targetBlend = expressiveBody ? 0f : 1f;
        listeningPostureBlend = Mathf.MoveTowards(listeningPostureBlend, targetBlend, Time.deltaTime * 4f);''','''        // A smile that arrives on the face alone (no positive body clip) used to sit on top of the full serious
        // resting face: lowered brows and pressed lips under raised mouth corners read as a forced smile or a smirk.
        bool positiveFace = !ambientFaceActive && faceVariation is FaintSmileFace or ApprovalAppraisalFaceAction or
            FollowingSmileFaceAction or "EM_01.approving_smile" or RealizationFaceAction;
        float targetBlend = expressiveBody ? 0f : positiveFace ? .3f : 1f;
        listeningPostureBlend = Mathf.MoveTowards(listeningPostureBlend, targetBlend, Time.deltaTime * 4f);''')
# 3. ambient faces: rarer than the contextual ones
rep('''        nextAmbientFace = now + 8.0 + ambientFaceRandom.NextDouble() * 12.0;
        ambientFaceActive = TryPlayFace(''','''        // Ten listeners at 8-20 s gave the room a meaningless face every second or two, several times the rate of the
        // faces that answer the talk (one per 3.2 s at most), so the evaluative ones were hard to tell apart.
        nextAmbientFace = now + 18.0 + ambientFaceRandom.NextDouble() * 18.0;
        ambientFaceActive = TryPlayFace(''')
rep('''        nextAmbientFace = 8.0 + ambientFaceRandom.NextDouble() * 12.0;
''','''        nextAmbientFace = 10.0 + ambientFaceRandom.NextDouble() * 22.0;
''')
if crlf: s=s.replace("\n","\r\n")
APPLY and open(p,"wb").write(s.encode("utf8"))
print("all anchors found; written" if APPLY else "all anchors found (dry run)", crlf)