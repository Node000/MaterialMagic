using UnityEngine;
using UnityEngine.EventSystems;

#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "MagicSlotClickHandler")]
#endif
public class MagicSlotClickHandler : MonoBehaviour, IPointerClickHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    private HandSystemUI owner;
    private int slotIndex;
    private bool dragActive;
    private bool suppressClick;

    public void Bind(HandSystemUI owner, int slotIndex)
    {
        this.owner = owner;
        this.slotIndex = slotIndex;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        suppressClick = false;
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
            return;

        if (owner == null || !owner.CanBeginMagicBookReorder || !owner.IsMagicSlotOccupied(slotIndex))
            return;

        dragActive = owner.BeginMagicBookDrag(slotIndex, (RectTransform)transform, eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!dragActive || owner == null)
            return;

        owner.MoveMagicBookDrag(eventData);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (!dragActive)
            return;

        dragActive = false;
        suppressClick = true;
        if (owner != null)
            owner.EndMagicBookDrag(eventData);
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (suppressClick)
        {
            suppressClick = false;
            return;
        }

        if (eventData != null && eventData.button == PointerEventData.InputButton.Right)
        {
            if (owner?.GetUIManager().TutorialManager?.IsTutorialRun != true)
                owner?.ShowDebugMagicReplacementDropdown(slotIndex, eventData.position);
            return;
        }

        if (eventData != null && eventData.button != PointerEventData.InputButton.Left)
            return;

        if (owner != null)
        {
            TutorialManagerUI tutorialManager = owner.GetUIManager().TutorialManager;
            if (tutorialManager != null && tutorialManager.ConsumeBlockingTutorialClick(eventData))
                return;
        }

        // 道具获取（奖励/事件/商店）只在有空槽时生效，已移除“点选道具槽覆盖”的替换机制；
        // 因此点击道具槽只可能是强化目标或卖出道具。
        if (owner != null && owner.HasPendingMagicModifier)
            owner.TryApplyPendingMagicModifier(slotIndex);
        else if (owner != null && owner.HasPendingMaterialModifier)
            owner.TryApplyPendingMaterialModifierToSelectedHandCard(slotIndex);
        else
            owner?.ShowMagicSellPopup(GetComponent<MagicItemView>(), slotIndex);
    }
}
