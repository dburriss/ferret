---
title: CheckoutFlow
description: Coordinates address, delivery and payment steps at checkout
tags: [Orders]
---

# CheckoutFlow

A thin orchestration layer. It calls DeliverySlotApi for slots, PaymentsApi for the payment and OrderManager to place the order.
