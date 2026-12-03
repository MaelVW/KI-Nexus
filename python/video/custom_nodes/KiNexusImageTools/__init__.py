import logging

import comfy.bg_removal_model
import comfy.model_management
import comfy.model_patcher
import comfy.storage
import comfy.utils
import folder_paths
import torch
from spandrel import ImageModelDescriptor, ModelLoader

logger = logging.getLogger("kinexus_image_tools")


class KiNexusLoadBackgroundRemovalModel:
    @classmethod
    def INPUT_TYPES(cls):
        return {"required": {"model_name": (folder_paths.get_filename_list("background_removal"),)}}

    RETURN_TYPES = ("KINEXUS_BG_MODEL",)
    FUNCTION = "load_model"
    CATEGORY = "KI-Nexus/Bildbearbeitung"

    def load_model(self, model_name):
        path = folder_paths.get_full_path_or_raise("background_removal", model_name)
        model = comfy.bg_removal_model.load(path)
        if model is None:
            raise RuntimeError(f"Das Hintergrundmodell ist ungültig: {model_name}")
        return (model,)


class KiNexusRemoveBackground:
    @classmethod
    def INPUT_TYPES(cls):
        return {"required": {"image": ("IMAGE",), "model": ("KINEXUS_BG_MODEL",)}}

    RETURN_TYPES = ("IMAGE",)
    FUNCTION = "remove"
    CATEGORY = "KI-Nexus/Bildbearbeitung"

    def remove(self, image, model):
        mask = model.encode_image(image)
        alpha = mask.unsqueeze(-1).to(device=image.device, dtype=image.dtype)
        return (torch.cat((image[..., :3], alpha), dim=-1),)


class KiNexusLoadUpscaleModel:
    @classmethod
    def INPUT_TYPES(cls):
        return {"required": {"model_name": (folder_paths.get_filename_list("upscale_models"),)}}

    RETURN_TYPES = ("KINEXUS_UPSCALE_MODEL",)
    FUNCTION = "load_model"
    CATEGORY = "KI-Nexus/Bildbearbeitung"

    def load_model(self, model_name):
        path = folder_paths.get_full_path_or_raise("upscale_models", model_name)
        state = comfy.utils.load_torch_file(path, safe_load=True)
        if "module.layers.0.residual_group.blocks.0.norm1.weight" in state:
            state = comfy.utils.state_dict_prefix_replace(state, {"module.": ""})
        model = ModelLoader().load_from_state_dict(state).eval()
        if not isinstance(model, ImageModelDescriptor):
            raise RuntimeError(f"Das Hochskalierungsmodell ist ungültig: {model_name}")
        model.patcher = comfy.model_patcher.CoreModelPatcher(
            model.model,
            load_device=comfy.model_management.get_torch_device(),
            offload_device=comfy.model_management.unet_offload_device(),
            fast_disk=comfy.storage.state_dict_fast_disk(state),
        )
        return (model,)


class KiNexusUpscaleImage:
    @classmethod
    def INPUT_TYPES(cls):
        return {
            "required": {
                "model": ("KINEXUS_UPSCALE_MODEL",),
                "image": ("IMAGE",),
                "scale": ("INT", {"default": 4, "min": 2, "max": 4, "step": 2}),
            }
        }

    RETURN_TYPES = ("IMAGE",)
    FUNCTION = "upscale"
    CATEGORY = "KI-Nexus/Bildbearbeitung"

    def upscale(self, model, image, scale):
        if scale not in (2, 4) or model.scale != 4:
            raise ValueError("Erwartet wird ein 4×-Modell und eine Ausgabe mit 2× oder 4×.")

        device = model.patcher.load_device
        alpha = image[..., 3:4] if image.shape[-1] == 4 else None
        rgb = image[..., :3]
        memory_required = (512 * 512 * 3) * rgb.element_size() * max(model.scale, 1.0) * 384.0
        memory_required += rgb.nelement() * rgb.element_size()
        comfy.model_management.load_models_gpu([model.patcher], memory_required=memory_required, force_full_load=True)

        tensor = rgb.movedim(-1, -3).to(device)
        tile = 512
        overlap = 32
        output_device = comfy.model_management.intermediate_device()
        while True:
            try:
                progress = comfy.utils.ProgressBar(
                    comfy.utils.get_tiled_scale_steps(tensor.shape[3], tensor.shape[2], tile_x=tile, tile_y=tile, overlap=overlap)
                )
                result = comfy.utils.tiled_scale(
                    tensor,
                    lambda block: model(block.float()),
                    tile_x=tile,
                    tile_y=tile,
                    overlap=overlap,
                    upscale_amount=model.scale,
                    pbar=progress,
                    output_device=output_device,
                )
                break
            except Exception as error:
                comfy.model_management.raise_non_oom(error)
                tile //= 2
                if tile < 128:
                    raise

        result = torch.clamp(result.movedim(-3, -1), min=0, max=1.0).to(comfy.model_management.intermediate_dtype())
        if scale == 2:
            height, width = result.shape[1:3]
            result = comfy.utils.common_upscale(result.movedim(-1, -3), width // 2, height // 2, "bicubic", "disabled").movedim(-3, -1)
        if alpha is not None:
            alpha = comfy.utils.common_upscale(alpha.movedim(-1, -3), result.shape[2], result.shape[1], "bilinear", "disabled")
            result = torch.cat((result, alpha.movedim(-3, -1).to(result)), dim=-1)
        return (result,)


NODE_CLASS_MAPPINGS = {
    "KiNexusLoadBackgroundRemovalModel": KiNexusLoadBackgroundRemovalModel,
    "KiNexusRemoveBackground": KiNexusRemoveBackground,
    "KiNexusLoadUpscaleModel": KiNexusLoadUpscaleModel,
    "KiNexusUpscaleImage": KiNexusUpscaleImage,
}

NODE_DISPLAY_NAME_MAPPINGS = {
    "KiNexusLoadBackgroundRemovalModel": "KI-Nexus BiRefNet laden",
    "KiNexusRemoveBackground": "KI-Nexus Hintergrund entfernen",
    "KiNexusLoadUpscaleModel": "KI-Nexus Upscaler laden",
    "KiNexusUpscaleImage": "KI-Nexus Bild hochskalieren",
}
