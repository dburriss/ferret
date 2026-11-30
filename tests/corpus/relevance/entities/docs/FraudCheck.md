---
title: FraudCheck
description: Scores each order for fraud risk before it is released
tags: [Fraud]
---

# FraudCheck

Called by OrderManager before an order goes to the warehouse. It asks FraudModel for a score and holds orders above the threshold for manual review.
